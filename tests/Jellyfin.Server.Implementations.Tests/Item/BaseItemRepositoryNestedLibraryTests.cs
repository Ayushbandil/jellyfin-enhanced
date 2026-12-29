using System;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using Xunit;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// The folder of a library can be inside the folder of another library. The items in it carry the
/// top parent of the outer library.
/// </summary>
public sealed class BaseItemRepositoryNestedLibraryTests : SqliteDbTestFixture
{
    private static readonly Guid _outer = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid _nested = Guid.Parse("22222222-0000-0000-0000-000000000001");
    private static readonly Guid _separate = Guid.Parse("33333333-0000-0000-0000-000000000001");

    private readonly ItemTypeLookup _itemTypeLookup = new();
    private readonly BaseItemRepository _repository;

    public BaseItemRepositoryNestedLibraryTests()
    {
        _repository = CreateBaseItemRepository(_itemTypeLookup);

        using var ctx = CreateDbContext();
        foreach (var id in new[] { _outer, _nested, _separate })
        {
            ctx.BaseItems.Add(new BaseItemEntity { Id = id, Type = _itemTypeLookup.BaseItemKindNames[BaseItemKind.Folder], IsFolder = true, TopParentId = id.Equals(_nested) ? _outer : id });
        }

        AddPhoto("in nested", _outer, _outer, _nested);
        AddPhoto("in outer", _outer, _outer);
        AddPhoto("in separate", _separate, _separate);
        ctx.SaveChanges();

        void AddPhoto(string name, Guid topParentId, params Guid[] ancestorIds)
        {
            var id = Guid.NewGuid();
            ctx.BaseItems.Add(new BaseItemEntity { Id = id, Type = _itemTypeLookup.BaseItemKindNames[BaseItemKind.Photo], Name = name, CleanName = name, PresentationUniqueKey = id.ToString("N"), TopParentId = topParentId });
            foreach (var ancestorId in ancestorIds)
            {
                ctx.AncestorIds.Add(new AncestorId { ItemId = id, ParentItemId = ancestorId, Item = null!, ParentItem = null! });
            }
        }
    }

    [Fact]
    public void GetItemList_NestedLibrary_ReturnsOnlyItsItems()
        => Assert.Equal(["in nested"], GetNames([_nested], [_nested]));

    [Fact]
    public void GetItemList_NestedAndSeparateLibrary_ReturnsBoth()
        => Assert.Equal(["in nested", "in separate"], GetNames([_nested, _separate], [_nested]));

    [Fact]
    public void GetItemList_NestedAndOuterLibrary_ReturnsEachItemOnce()
        => Assert.Equal(["in nested", "in outer"], GetNames([_nested, _outer], [_nested]));

    [Fact]
    public void GetItemList_SeparateLibrary_ReturnsNothingElse()
        => Assert.Equal(["in separate"], GetNames([_separate], []));

    private string[] GetNames(Guid[] topParentIds, Guid[] nestedIds)
        => _repository.GetItemList(new InternalItemsQuery
        {
            DtoOptions = new DtoOptions(false),
            IncludeItemTypes = [BaseItemKind.Photo],
            TopParentIds = topParentIds,
            NestedLibraryFolderIds = nestedIds
        }).Select(i => i.Name!).Order(StringComparer.Ordinal).ToArray();
}
