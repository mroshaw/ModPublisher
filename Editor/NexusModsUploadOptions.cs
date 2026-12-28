using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace DaftAppleGames.Editor.ModPublisher
{
    [Serializable]
    public sealed class NexusModsUploadOptions
    {
        [FormerlySerializedAs("fileId")]
        [Tooltip("Leave blank to create the first file on an existing Nexus mod page. The returned ID is saved automatically.")]
        [SerializeField] private string fileGroupId;
        [FormerlySerializedAs("modId")]
        [SerializeField] private string gameScopedModId;
        [SerializeField] private string gameDomain = "subnauticabelowzero";
        [SerializeField] private string displayName;
        [Tooltip("Plain-text summary shown on mod tiles and at the top of the Nexus mod page. Maximum 350 characters. Leave blank to keep the page's current summary.")]
        [TextArea(2, 4)]
        [SerializeField] private string shortDescription;
        [Tooltip("Text file containing the BBCode source of the Nexus mod page's Description. Leave empty to use Assets/Mods/<mod folder>/media/NexusDescription.txt. If neither exists, the page's current description is kept.")]
        [SerializeField] private TextAsset descriptionFile;
        [FormerlySerializedAs("description")]
        [TextArea(3, 8)]
        [SerializeField] private string fileDescription;
        [SerializeField] private string fileCategory = "main";
        [SerializeField] private bool archiveExistingVersion = true;
        [SerializeField] private bool updateModVersion = true;
        [SerializeField] private bool primaryModManagerDownload;
        [SerializeField] private bool allowModManagerDownload = true;
        [SerializeField] private bool showRequirementsPopup;

        public string FileGroupId
        {
            get => fileGroupId;
            internal set => fileGroupId = value;
        }
        public string GameScopedModId => gameScopedModId;
        public string GameDomain => gameDomain;
        public string DisplayName => displayName;
        public string ShortDescription
        {
            get => shortDescription;
            internal set => shortDescription = value;
        }
        public TextAsset DescriptionFile
        {
            get => descriptionFile;
            internal set => descriptionFile = value;
        }
        public string Description => fileDescription;
        public string FileCategory => fileCategory;
        public bool ArchiveExistingVersion => archiveExistingVersion;
        public bool UpdateModVersion => updateModVersion;
        public bool PrimaryModManagerDownload => primaryModManagerDownload;
        public bool AllowModManagerDownload => allowModManagerDownload;
        public bool ShowRequirementsPopup => showRequirementsPopup;
    }
}
