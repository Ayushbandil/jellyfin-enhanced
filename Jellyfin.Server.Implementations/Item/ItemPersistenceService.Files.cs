#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.Json;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using DbLinkedChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Follows files that were moved.
/// </summary>
public partial class ItemPersistenceService
{
    // Columns with the ID of an item that are not a foreign key, so that the database doesn't know about them
    private static readonly string[] _looseColumns =
    [
        nameof(BaseItemEntity.TopParentId), nameof(BaseItemEntity.SeasonId), nameof(BaseItemEntity.SeriesId),
        nameof(BaseItemEntity.OwnerId), nameof(BaseItemEntity.PrimaryVersionId), "ItemId"
    ];

    /// <summary>Finds every column that has the ID of an item.</summary>
    /// <param name="model">The model of the database.</param>
    /// <returns>The tables and columns.</returns>
    public static IReadOnlyList<(string Table, string Column)> GetItemIdColumns(IModel model)
    {
        var columns = new HashSet<(string, string)>();
        foreach (var type in model.GetEntityTypes())
        {
            var table = type.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var property in type.GetProperties().Where(p => p.ClrType == typeof(Guid) || p.ClrType == typeof(Guid?)))
            {
                if ((type.ClrType == typeof(BaseItemEntity) && property.IsPrimaryKey())
                    || property.GetContainingForeignKeys().Any(k => k.PrincipalEntityType.ClrType == typeof(BaseItemEntity))
                    || _looseColumns.Contains(property.Name))
                {
                    columns.Add((table, property.GetColumnName()));
                }
            }
        }

        return columns.ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<Guid> GetIdsByPath(string path, bool isFolder)
    {
        using var context = _dbProvider.CreateDbContext();
        var prefix = path + Path.DirectorySeparatorChar;
        return context.BaseItems
            .Where(e => e.Path == path || (isFolder && e.Path != null && e.Path.StartsWith(prefix)))
            .Select(e => new { e.Id, e.Path })
            .AsEnumerable()
            .OrderBy(e => e.Path!.Length)
            .Select(e => e.Id)
            .ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<SavedItem> GetSavedItems(IReadOnlyList<Guid> ids)
    {
        using var context = _dbProvider.CreateDbContext();
        var users = context.UserData.AsNoTracking().WhereOneOrMany(ids, e => e.ItemId).ToArray().ToLookup(e => e.ItemId);
        var links = context.LinkedChildren.AsNoTracking()
            .Where(e => e.ChildType == DbLinkedChildType.Manual)
            .WhereOneOrMany(ids, e => e.ChildId)
            .ToArray()
            .ToLookup(e => e.ChildId);
        return context.BaseItems.WhereOneOrMany(ids, e => e.Id)
            .Select(e => new { e.Id, e.Path, e.DateCreated })
            .AsEnumerable()
            .Select(e => new SavedItem(
                e.Path!,
                e.DateCreated,
                users[e.Id].DistinctBy(u => u.UserId).Select(u => new SavedUserData(u.UserId, new UserItemData
                {
                    Key = u.CustomDataKey,
                    AudioStreamIndex = u.AudioStreamIndex,
                    IsFavorite = u.IsFavorite,
                    LastPlayedDate = u.LastPlayedDate,
                    Likes = u.Likes,
                    PlaybackPositionTicks = u.PlaybackPositionTicks,
                    PlayCount = u.PlayCount,
                    Played = u.Played,
                    Rating = u.Rating,
                    SubtitleStreamIndex = u.SubtitleStreamIndex
                })).ToArray(),
                links[e.Id].Select(l => new SavedLink(l.ParentId, l.SortOrder)).ToArray()))
            .ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<Guid> MoveItems(IReadOnlyList<ItemMove> moves)
    {
        ArgumentOutOfRangeException.ThrowIfZero(moves.Count);

        using var context = _dbProvider.CreateDbContext();
        using var transaction = context.Database.BeginTransaction();
        var connection = context.Database.GetDbConnection();
        var dbTransaction = transaction.GetDbTransaction();

        void Execute(string sql)
        {
            using var command = connection.CreateCommand();
            command.Transaction = dbTransaction;
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        void Insert<T>(string table, IEnumerable<KeyValuePair<T, T>> pairs)
        {
            using var command = connection.CreateCommand();
            command.Transaction = dbTransaction;
            command.CommandText = $"INSERT OR IGNORE INTO temp.{table} VALUES ($old, $new)";
            var (oldValue, newValue) = (AddParameter(command, "$old"), AddParameter(command, "$new"));
            foreach (var pair in pairs)
            {
                (oldValue.Value, newValue.Value) = (pair.Key, pair.Value);
                command.ExecuteNonQuery();
            }
        }

        // The rows refer to each other, so they only fit together again at the end
        Execute("PRAGMA defer_foreign_keys = ON");
        Execute("DROP TABLE IF EXISTS temp.MovedItems; CREATE TEMP TABLE MovedItems (Old TEXT PRIMARY KEY, New TEXT) WITHOUT ROWID");
        Execute("DROP TABLE IF EXISTS temp.MovedKeys; CREATE TEMP TABLE MovedKeys (Old TEXT PRIMARY KEY, New TEXT) WITHOUT ROWID");
        Insert("MovedItems", moves.Where(m => !m.OldId.Equals(m.NewId)).Select(m => KeyValuePair.Create(m.OldId, m.NewId)));
        Insert("MovedKeys", moves.SelectMany(m => m.Keys).Where(k => k.Key != k.Value));

        foreach (var (table, column) in GetItemIdColumns(context.Model))
        {
            Execute($"UPDATE \"{table}\" SET \"{column}\" = (SELECT New FROM temp.MovedItems WHERE Old = \"{column}\") WHERE \"{column}\" IN (SELECT Old FROM temp.MovedItems)");
        }

        Execute("UPDATE UserData SET CustomDataKey = (SELECT New FROM temp.MovedKeys WHERE Old = CustomDataKey) WHERE CustomDataKey IN (SELECT Old FROM temp.MovedKeys) AND ItemId IN (SELECT New FROM temp.MovedItems)");
        Execute("DROP TABLE temp.MovedItems; DROP TABLE temp.MovedKeys");

        foreach (var part in moves.Chunk(500))
        {
            var ids = part.Select(m => m.NewId).ToArray();
            var byId = part.ToDictionary(m => m.NewId);
            foreach (var entity in context.BaseItems.WhereOneOrMany(ids, e => e.Id).ToArray())
            {
                var move = byId[entity.Id];
                entity.Path = move.NewPath;
                entity.Data = ReplaceInJson(entity.Data, move.Paths);
                entity.ParentId = move.NewParentId ?? entity.ParentId;
                entity.Type = move.NewType ?? entity.Type;
            }

            foreach (var image in context.BaseItemImageInfos.WhereOneOrMany(ids, e => e.ItemId).ToArray())
            {
                var move = byId[image.ItemId];
                image.Path = ReplaceId(ReplacePath(image.Path, move.Paths), move.OldId, move.NewId);
            }

            foreach (var stream in context.MediaStreamInfos.WhereOneOrMany(ids, e => e.ItemId).Where(e => e.Path != null).ToArray())
            {
                stream.Path = ReplacePath(stream.Path!, byId[stream.ItemId].Paths);
            }

            context.SaveChanges();
            context.ChangeTracker.Clear();
        }

        var parents = context.LinkedChildren
            .Where(e => e.ChildType == DbLinkedChildType.Manual)
            .WhereOneOrMany(moves.Select(m => m.NewId).ToArray(), e => e.ChildId)
            .Select(e => e.ParentId)
            .Distinct()
            .ToArray();
        transaction.Commit();
        return parents;
    }

    private static DbParameter AddParameter(DbCommand command, string name)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        command.Parameters.Add(parameter);
        return parameter;
    }

    private static string ReplacePath(string path, IReadOnlyList<KeyValuePair<string, string>> paths)
    {
        foreach (var (oldPath, newPath) in paths)
        {
            if (UploadOverlay.IsSameOrUnder(path, oldPath))
            {
                return newPath + path[oldPath.Length..];
            }
        }

        return path;
    }

    // Images that Jellyfin made are in a folder that is named after the item
    private static string ReplaceId(string path, Guid oldId, Guid newId)
    {
        var (oldName, newName) = (oldId.ToString("N"), newId.ToString("N"));
        var index = path.IndexOf(oldName, StringComparison.OrdinalIgnoreCase);
        return index < 3 || !path.AsSpan(index - 3, 2).Equals(oldName.AsSpan(0, 2), StringComparison.OrdinalIgnoreCase)
            ? path
            : string.Concat(path.AsSpan(0, index - 3), newName.AsSpan(0, 2), path.AsSpan(index - 1, 1), newName) + path[(index + 32)..];
    }

    private static string? ReplaceInJson(string? json, IReadOnlyList<KeyValuePair<string, string>> paths)
    {
        // The paths of further parts and versions of a video
        static string Quote(string text) => JsonSerializer.Serialize(text, global::Jellyfin.Extensions.Json.JsonDefaults.Options)[..^1];
        foreach (var (oldPath, newPath) in paths)
        {
            var (quotedOld, quotedNew) = (Quote(oldPath), Quote(newPath));
            var separator = Quote(Path.DirectorySeparatorChar.ToString())[1..];
            json = json?.Replace(quotedOld + separator, quotedNew + separator, StringComparison.Ordinal)
                .Replace(quotedOld + "\"", quotedNew + "\"", StringComparison.Ordinal);
        }

        return json;
    }
}
