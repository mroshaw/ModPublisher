using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace DaftAppleGames.Editor.ModPublisher
{
    public sealed class NexusModPublishingTarget : IModPublishingTarget
    {
        private const string ModsFolder = "Assets/Mods/";
        private const string DefaultDescriptionFile = "media/NexusDescription.txt";
        private const int MaximumShortDescriptionLength = 350;

        public ModHostingSite Site => ModHostingSite.Nexus;
        public string DisplayName => "Nexus Mods";

        public bool TryValidate(ModPublishingContext context, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(context.NexusApiKey))
            {
                error = "Enter your Nexus Mods personal API key.";
                return false;
            }

            NexusModsUploadOptions options = context.Entry.NexusMods;
            if (options == null)
            {
                error = "Configure the Nexus Mods upload options.";
                return false;
            }

            if (!TryValidatePageText(context.Entry, out bool hasPageText, out error))
            {
                return false;
            }

            bool needsModId = string.IsNullOrWhiteSpace(options.FileGroupId) ||
                              hasPageText ||
                              !string.IsNullOrWhiteSpace(context.Changelog);
            if (needsModId &&
                string.IsNullOrWhiteSpace(options.GameScopedModId))
            {
                error = "Enter the Nexus game-scoped mod ID from the mod page URL when creating a file or providing a changelog, short description or description file.";
                return false;
            }

            if (needsModId &&
                string.IsNullOrWhiteSpace(options.GameDomain))
            {
                error = "Enter the Nexus game domain when creating a file or providing a changelog, short description or description file.";
                return false;
            }

            return true;
        }

        public string Describe(ModPublishingContext context) =>
            (string.IsNullOrWhiteSpace(context.Entry.NexusMods.FileGroupId)
                ? $"New Nexus Mods file on {context.Entry.NexusMods.GameDomain}/mods/{context.Entry.NexusMods.GameScopedModId}"
                : $"Nexus Mods file group {context.Entry.NexusMods.FileGroupId}") +
            DescribePageUpdates(context.Entry);

        public async Task<ModPublishingResult> PublishAsync(
            ModPublishingContext context,
            IProgress<UploadProgress> progress,
            CancellationToken cancellationToken)
        {
            using (NexusModsApiClient client = new NexusModsApiClient(context.NexusApiKey))
            {
                string descriptionFilePath = GetDescriptionFilePath(context.Entry);
                bool creatingFile = string.IsNullOrWhiteSpace(context.Entry.NexusMods.FileGroupId);
                string identifier = await client.UploadNewVersionAsync(
                    context.Entry.NexusMods,
                    context.ArchivePath,
                    context.Version,
                    context.Changelog,
                    progress,
                    cancellationToken,
                    () => ModVersionSettings.Instance.SaveSettings(),
                    descriptionFilePath == null ? null : File.ReadAllText(descriptionFilePath));
                return new ModPublishingResult(identifier, creatingFile
                    ? $"Nexus file Group ID: {identifier} (saved to mod configuration)"
                    : $"Nexus version ID: {identifier}");
            }
        }

        /// <summary>
        /// Checks that the mod page's text can be updated without publishing a file
        /// </summary>
        public bool TryValidatePageUpdate(ModVersionEntry entry, string apiKey, out string error)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                error = "Enter your Nexus Mods personal API key.";
                return false;
            }

            if (!TryValidatePageText(entry, out bool hasPageText, out error))
            {
                return false;
            }

            if (!hasPageText)
            {
                error = "Enter a Short Description or provide a Description File before updating the Nexus mod page.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(entry.NexusMods.GameScopedModId) ||
                string.IsNullOrWhiteSpace(entry.NexusMods.GameDomain))
            {
                error = "Enter the Nexus game domain and the game-scoped mod ID from the mod page URL.";
                return false;
            }

            return true;
        }

        public string DescribePageUpdate(ModVersionEntry entry) =>
            $"{entry.NexusMods.GameDomain}/mods/{entry.NexusMods.GameScopedModId}" + DescribePageUpdates(entry);

        /// <summary>
        /// Updates the mod page's short description and description without publishing a file
        /// </summary>
        public async Task UpdatePageAsync(
            ModVersionEntry entry,
            string apiKey,
            IProgress<UploadProgress> progress,
            CancellationToken cancellationToken)
        {
            using (NexusModsApiClient client = new NexusModsApiClient(apiKey))
            {
                string descriptionFilePath = GetDescriptionFilePath(entry);
                await client.UpdateModPageAsync(
                    entry.NexusMods,
                    descriptionFilePath == null ? null : File.ReadAllText(descriptionFilePath),
                    progress,
                    cancellationToken);
            }
        }

        /// <summary>
        /// Checks that the mod page's text can be fetched and saved to the mod
        /// </summary>
        public bool TryValidatePageDownload(ModVersionEntry entry, string apiKey, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                error = "Enter your Nexus Mods personal API key.";
                return false;
            }

            if (!int.TryParse(entry.NexusMods.GameScopedModId, out _) ||
                string.IsNullOrWhiteSpace(entry.NexusMods.GameDomain))
            {
                error = "Enter the Nexus game domain and the game-scoped mod ID from the mod page URL.";
                return false;
            }

            if (GetDescriptionSavePath(entry) == null)
            {
                error = "Assign a Description File, or a Manifest or plugin script inside the mod's folder under Assets/Mods.";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Gets the text currently on the mod page
        /// </summary>
        public async Task<NexusModPageText> GetPageTextAsync(
            ModVersionEntry entry,
            string apiKey,
            CancellationToken cancellationToken)
        {
            using (NexusModsApiClient client = new NexusModsApiClient(apiKey))
            {
                return await client.GetModPageTextAsync(
                    entry.NexusMods.GameDomain,
                    int.Parse(entry.NexusMods.GameScopedModId),
                    cancellationToken);
            }
        }

        /// <summary>
        /// Returns the path that the mod page's description is saved to, which may not exist yet
        /// </summary>
        public static string GetDescriptionSavePath(ModVersionEntry entry) =>
            entry.NexusMods.DescriptionFile != null
                ? AssetDatabase.GetAssetPath(entry.NexusMods.DescriptionFile)
                : GetDefaultDescriptionFilePath(AssetDatabase.GetAssetPath(entry.Manifest)) ??
                  GetDefaultDescriptionFilePath(AssetDatabase.GetAssetPath(entry.PluginScript));

        /// <summary>
        /// Returns the default description file path for the mod folder containing the given asset,
        /// or null when the asset is not in a folder under Assets/Mods
        /// </summary>
        public static string GetDefaultDescriptionFilePath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath) ||
                !assetPath.StartsWith(ModsFolder, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            int modFolderEnd = assetPath.IndexOf('/', ModsFolder.Length);
            return modFolderEnd < 0
                ? null
                : assetPath.Substring(0, modFolderEnd + 1) + DefaultDescriptionFile;
        }

        private static bool TryValidatePageText(ModVersionEntry entry, out bool hasPageText, out string error)
        {
            hasPageText = false;
            error = null;
            string descriptionFilePath = GetDescriptionFilePath(entry);
            if (descriptionFilePath != null && string.IsNullOrWhiteSpace(File.ReadAllText(descriptionFilePath)))
            {
                error = $"The Nexus description file is empty:\n{descriptionFilePath}";
                return false;
            }

            // Nexus collapses whitespace before checking the length
            string shortDescription = Regex.Replace(entry.NexusMods.ShortDescription ?? string.Empty, "\\s+", " ").Trim();
            if (shortDescription.Length > MaximumShortDescriptionLength)
            {
                error = $"The Nexus short description is {shortDescription.Length} characters. The maximum is {MaximumShortDescriptionLength}.";
                return false;
            }

            hasPageText = descriptionFilePath != null || shortDescription.Length > 0;
            return true;
        }

        private static string GetDescriptionFilePath(ModVersionEntry entry)
        {
            string path = GetDescriptionSavePath(entry);
            return entry.NexusMods.DescriptionFile != null || File.Exists(path) ? path : null;
        }

        private static string DescribePageUpdates(ModVersionEntry entry)
        {
            string descriptionFilePath = GetDescriptionFilePath(entry);
            string updates = descriptionFilePath == null
                ? "\n   Page description: unchanged (no description file found)"
                : $"\n   Page description: {descriptionFilePath}";
            return string.IsNullOrWhiteSpace(entry.NexusMods.ShortDescription)
                ? updates
                : updates + "\n   Short description: updated";
        }
    }
}
