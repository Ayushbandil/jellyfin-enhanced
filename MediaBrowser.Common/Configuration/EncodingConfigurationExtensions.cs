using System;
using System.IO;
using MediaBrowser.Model.Configuration;

namespace MediaBrowser.Common.Configuration
{
    /// <summary>
    /// Class containing extension methods for working with the encoding configuration.
    /// </summary>
    public static class EncodingConfigurationExtensions
    {
        /// <summary>
        /// Gets the encoding options.
        /// </summary>
        /// <param name="configurationManager">The configuration manager.</param>
        /// <returns>The encoding options.</returns>
        public static EncodingOptions GetEncodingOptions(this IConfigurationManager configurationManager)
            => configurationManager.GetConfiguration<EncodingOptions>("encoding");

        /// <summary>
        /// Retrieves the transcoding temp path from the encoding configuration, falling back to a default if no path
        /// is specified in configuration or if the configured path is unavailable, e.g. because its drive is not connected.
        /// If the directory does not exist, it will be created.
        /// </summary>
        /// <param name="configurationManager">The configuration manager.</param>
        /// <returns>The transcoding temp path.</returns>
        /// <exception cref="UnauthorizedAccessException">If the default directory does not exist, and the caller does not have the required permission to create it.</exception>
        /// <exception cref="NotSupportedException">If there is a custom path transcoding path specified, but it is invalid.</exception>
        /// <exception cref="IOException">If the default directory does not exist, and it also could not be created.</exception>
        /// <exception cref="InvalidOperationException">If the directory is already used by Jellyfin for another purpose.</exception>
        public static string GetTranscodePath(this IConfigurationManager configurationManager)
        {
            var applicationPaths = configurationManager.CommonApplicationPaths;
            var configuredPath = configurationManager.GetEncodingOptions().TranscodingTempPath;
            if (!string.IsNullOrEmpty(configuredPath))
            {
                try
                {
                    applicationPaths.CreateAndCheckMarker(configuredPath, "transcode", true);
                    return configuredPath;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The configured path can't be used right now. Keep the setting, so that it is used again once it is available.
                }
            }

            var defaultPath = Path.Combine(applicationPaths.CachePath, "transcodes");
            applicationPaths.CreateAndCheckMarker(defaultPath, "transcode", true);
            return defaultPath;
        }
    }
}
