using System;
using ThunderKit.Core.Manifests;
using UnityEditor;
using UnityEngine;

namespace DaftAppleGames.Editor.ModPublisher
{
    [Serializable]
    public class ModVersionEntry
    {
        [SerializeField] private string name;
        [SerializeField] private MonoScript pluginScript;
        [SerializeField] private Manifest manifest;
        [SerializeField] private ModVersion version = new ModVersion(1, 0, 0);
        [SerializeField, HideInInspector] private ModVersion currentPublishedVersion = new ModVersion();
        [Tooltip("Sent to every selected publishing site. Cleared once the mod has been published successfully to all of them.")]
        [SerializeField, HideInInspector, TextArea(3, 10)] private string changeLogForNextPublish = string.Empty;
        [Tooltip("Select every hosting site that receives this mod when Publish is clicked.")]
        [SerializeField] private ModHostingSite publishingSites = ModHostingSite.Nexus;
        [SerializeField] private NexusModsUploadOptions nexusMods = new NexusModsUploadOptions();
        [SerializeField] private GitHubReleaseOptions gitHub = new GitHubReleaseOptions();

        public string Name => name;
        public MonoScript PluginScript => pluginScript;
        public Manifest Manifest => manifest;
        public ModVersion Version => version;
        public ModVersion CurrentPublishedVersion => currentPublishedVersion;
        public string ChangeLogForNextPublish => changeLogForNextPublish;
        public ModHostingSite PublishingSites => publishingSites;
        public NexusModsUploadOptions NexusMods => nexusMods;
        public GitHubReleaseOptions GitHub => gitHub;
        public bool PublishesTo(ModHostingSite site) => (publishingSites & site) == site;

        public void ClearChangeLogForNextPublish()
        {
            changeLogForNextPublish = string.Empty;
        }
    }
}
