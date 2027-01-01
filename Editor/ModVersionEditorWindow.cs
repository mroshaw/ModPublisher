using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using ThunderKit.Core.Pipelines;
using UnityEditor;
using UnityEngine;

namespace DaftAppleGames.Editor.ModPublisher
{
    public sealed class ModVersionEditorWindow : EditorWindow
    {
        private enum VersionComponent
        {
            Major,
            Minor,
            Patch
        }

        private const string WindowTitle = "Mod Publisher";
        private const string NexusApiKeyEditorPrefsKey = "DaftAppleModTools.NexusMods.ApiKey";
        private const string GitHubTokenEditorPrefsKey = "DaftAppleModTools.GitHub.Token";
        private const string StagingArchiveFolder = "ThunderKit/NexusMods";
        private const double PersistenceDelaySeconds = 0.75d;
        private const float EditorLabelWidth = 230.0f;
        private const string VersionConstantPattern =
            "(?<prefix>\\b(?:private|internal|public|protected)\\s+const\\s+string\\s+VersionString\\s*=\\s*\")(?<version>[^\"]*)(?<suffix>\"\\s*;)";
        private const string BaseUnityPluginClassPattern =
            "\\bclass\\s+[A-Za-z_][A-Za-z0-9_]*\\s*:\\s*[^\\{;]*\\bBaseUnityPlugin\\b";

        private SerializedObject settingsObject;
        private SerializedProperty modsProperty;
        private SerializedProperty gitHubOwnerProperty;
        private SerializedProperty gitHubRepositoryProperty;
        private SerializedProperty releasePipelineProperty;
        private Vector2 scrollPosition;
        private string nexusApiKey;
        private string gitHubToken;
        private int uploadingModIndex = -1;
        private float uploadProgress;
        private string uploadStatus;
        private CancellationTokenSource uploadCancellation;
        private bool settingsSavePending;
        private bool connectionSavePending;
        private bool showPublishingConnections;
        private bool clearTextFocus;
        private double persistenceDueTime;
        private readonly HashSet<ModVersionEntry> expandedPublishRows = new HashSet<ModVersionEntry>();
        private readonly IModPublishingTarget[] publishingTargets =
        {
            new NexusModPublishingTarget(),
            new GitHubModPublishingTarget()
        };

        [MenuItem("Tools/Mod Publisher")]
        public static void ShowWindow()
        {
            ModVersionEditorWindow window = GetWindow<ModVersionEditorWindow>();
            window.titleContent = new GUIContent(WindowTitle);
            window.minSize = new Vector2(820.0f, 360.0f);
        }

        private void OnEnable()
        {
            settingsObject = new SerializedObject(ModVersionSettings.Instance);
            modsProperty = settingsObject.FindProperty("mods");
            gitHubOwnerProperty = settingsObject.FindProperty("gitHubOwner");
            gitHubRepositoryProperty = settingsObject.FindProperty("gitHubRepository");
            releasePipelineProperty = settingsObject.FindProperty("releasePipeline");
            nexusApiKey = EditorPrefs.GetString(NexusApiKeyEditorPrefsKey, string.Empty);
            gitHubToken = EditorPrefs.GetString(GitHubTokenEditorPrefsKey, string.Empty);
            EditorApplication.update -= SavePendingChanges;
            EditorApplication.update += SavePendingChanges;
        }

        private void OnDisable()
        {
            EditorApplication.update -= SavePendingChanges;
            SavePendingChanges(true);

            if (uploadCancellation != null)
            {
                uploadCancellation.Cancel();
            }
        }

        private void OnGUI()
        {
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = EditorLabelWidth;
            settingsObject.Update();

            // A focused text area keeps showing its old text after the change log is cleared
            if (clearTextFocus)
            {
                GUI.FocusControl(null);
                clearTextFocus = false;
            }

            EditorGUILayout.HelpBox(
                "Bumping updates the master version, plugin VersionString, and Manifest version. Publishing runs the Release Pipeline, if one is set, then sends the generated ThunderKit/NexusMods ZIP to every site checked on the mod.",
                MessageType.Info);

            DrawConnections();
            EditorGUILayout.PropertyField(releasePipelineProperty);

            scrollPosition = EditorGUILayout.BeginScrollView(scrollPosition);
            DrawModsList();
            ApplySettingsChanges();
            EditorGUILayout.Space();

            for (int index = 0; index < modsProperty.arraySize; index++)
            {
                DrawVersionButtons(index);
            }

            EditorGUILayout.EndScrollView();

            ApplySettingsChanges();

            EditorGUIUtility.labelWidth = previousLabelWidth;
        }

        private void DrawModsList()
        {
            int previousSize = modsProperty.arraySize;
            EditorGUILayout.PropertyField(modsProperty, true);
            InitializeNewModEntries(previousSize);

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(uploadingModIndex >= 0 || modsProperty.arraySize < 2))
            {
                if (GUILayout.Button("Sort by Name", GUILayout.Width(120.0f)))
                {
                    SortModsByName();
                }
            }

            if (GUILayout.Button("Add Mod", GUILayout.Width(120.0f)))
            {
                int newIndex = modsProperty.arraySize;
                modsProperty.arraySize++;
                InitializeModEntry(modsProperty.GetArrayElementAtIndex(newIndex));
            }

            EditorGUILayout.EndHorizontal();
        }

        private void SortModsByName()
        {
            for (int index = 1; index < modsProperty.arraySize; index++)
            {
                string name = modsProperty.GetArrayElementAtIndex(index)
                    .FindPropertyRelative("name").stringValue;
                int destination = index;
                while (destination > 0 && StringComparer.OrdinalIgnoreCase.Compare(
                           modsProperty.GetArrayElementAtIndex(destination - 1)
                               .FindPropertyRelative("name").stringValue,
                           name) > 0)
                {
                    destination--;
                }

                if (destination != index)
                {
                    modsProperty.MoveArrayElement(index, destination);
                }
            }
        }

        private void InitializeNewModEntries(int previousSize)
        {
            for (int index = previousSize; index < modsProperty.arraySize; index++)
            {
                InitializeModEntry(modsProperty.GetArrayElementAtIndex(index));
            }
        }

        private static void InitializeModEntry(SerializedProperty entryProperty)
        {
            entryProperty.FindPropertyRelative("name").stringValue = string.Empty;
            entryProperty.FindPropertyRelative("pluginScript").objectReferenceValue = null;
            entryProperty.FindPropertyRelative("manifest").objectReferenceValue = null;
            SetVersion(entryProperty.FindPropertyRelative("version"), 1, 0, 0);
            SetVersion(entryProperty.FindPropertyRelative("currentPublishedVersion"), 0, 0, 0);
            entryProperty.FindPropertyRelative("changeLogForNextPublish").stringValue = string.Empty;
            entryProperty.FindPropertyRelative("publishingSites").intValue = (int)ModHostingSite.Nexus;

            SerializedProperty nexusMods = entryProperty.FindPropertyRelative("nexusMods");
            nexusMods.FindPropertyRelative("fileGroupId").stringValue = string.Empty;
            nexusMods.FindPropertyRelative("gameScopedModId").stringValue = string.Empty;
            nexusMods.FindPropertyRelative("gameDomain").stringValue = "subnauticabelowzero";
            nexusMods.FindPropertyRelative("displayName").stringValue = string.Empty;
            nexusMods.FindPropertyRelative("shortDescription").stringValue = string.Empty;
            nexusMods.FindPropertyRelative("descriptionFile").objectReferenceValue = null;
            nexusMods.FindPropertyRelative("fileDescription").stringValue = string.Empty;
            nexusMods.FindPropertyRelative("fileCategory").stringValue = "main";
            nexusMods.FindPropertyRelative("archiveExistingVersion").boolValue = true;
            nexusMods.FindPropertyRelative("updateModVersion").boolValue = true;
            nexusMods.FindPropertyRelative("primaryModManagerDownload").boolValue = false;
            nexusMods.FindPropertyRelative("allowModManagerDownload").boolValue = true;
            nexusMods.FindPropertyRelative("showRequirementsPopup").boolValue = false;

            SerializedProperty gitHub = entryProperty.FindPropertyRelative("gitHub");
            gitHub.FindPropertyRelative("tagNameTemplate").stringValue = "{archiveName}-v{version}";
            gitHub.FindPropertyRelative("releaseTitleTemplate").stringValue = "{displayName} v{version}";
            gitHub.FindPropertyRelative("targetCommitish").stringValue = string.Empty;
            gitHub.FindPropertyRelative("draft").boolValue = false;
            gitHub.FindPropertyRelative("prerelease").boolValue = false;
            gitHub.FindPropertyRelative("generateReleaseNotes").boolValue = false;
        }

        private static void SetVersion(
            SerializedProperty versionProperty,
            int major,
            int minor,
            int patch)
        {
            versionProperty.FindPropertyRelative("major").intValue = major;
            versionProperty.FindPropertyRelative("minor").intValue = minor;
            versionProperty.FindPropertyRelative("patch").intValue = patch;
        }

        private void DrawVersionButtons(int index)
        {
            ModVersionEntry entry = ModVersionSettings.Instance.Mods[index];
            SerializedProperty entryProperty = modsProperty.GetArrayElementAtIndex(index);
            SerializedProperty nameProperty = entryProperty.FindPropertyRelative("name");
            SerializedProperty versionProperty = entryProperty.FindPropertyRelative("version");
            SerializedProperty currentPublishedVersionProperty =
                entryProperty.FindPropertyRelative("currentPublishedVersion");
            string displayName = string.IsNullOrWhiteSpace(nameProperty.stringValue)
                ? $"Mod {index + 1}"
                : nameProperty.stringValue;
            string version = GetVersionString(versionProperty);
            string currentPublishedVersion = GetVersionString(currentPublishedVersionProperty);

            Rect entryRect = EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            if (version != currentPublishedVersion && Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(entryRect, new Color(1.0f, 0.15f, 0.15f, 0.25f));
            }

            EditorGUILayout.BeginHorizontal();
            bool expanded = EditorGUILayout.Foldout(
                expandedPublishRows.Contains(entry),
                $"{displayName}  v{version}",
                true,
                EditorStyles.foldout);
            if (expanded)
            {
                expandedPublishRows.Add(entry);
            }
            else
            {
                expandedPublishRows.Remove(entry);
            }

            EditorGUILayout.LabelField(
                $"Current published: v{currentPublishedVersion}",
                GUILayout.Width(190.0f));

            if (!expanded)
            {
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.EndVertical();
                EditorGUILayout.Space();
                return;
            }

            if (GUILayout.Button("Major +", GUILayout.Width(90.0f)))
            {
                BumpVersion(index, VersionComponent.Major);
            }

            if (GUILayout.Button("Minor +", GUILayout.Width(90.0f)))
            {
                BumpVersion(index, VersionComponent.Minor);
            }

            if (GUILayout.Button("Patch +", GUILayout.Width(90.0f)))
            {
                BumpVersion(index, VersionComponent.Patch);
            }

            EditorGUILayout.EndHorizontal();

            EditorGUILayout.PropertyField(entryProperty.FindPropertyRelative("changeLogForNextPublish"), true);
            DrawPublishButtons(index, displayName, version);
            EditorGUILayout.EndVertical();
            EditorGUILayout.Space();
        }

        private void DrawConnections()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            showPublishingConnections = EditorGUILayout.Foldout(
                showPublishingConnections,
                "Publishing Connections",
                true);
            if (!showPublishingConnections)
            {
                EditorGUILayout.EndVertical();
                return;
            }

            string changedNexusApiKey = EditorGUILayout.PasswordField("Nexus personal API key", nexusApiKey);
            if (changedNexusApiKey != nexusApiKey)
            {
                nexusApiKey = changedNexusApiKey;
                SchedulePersistence(false, true);
            }

            EditorGUILayout.PropertyField(gitHubOwnerProperty, new GUIContent("GitHub repository owner"));
            EditorGUILayout.PropertyField(gitHubRepositoryProperty, new GUIContent("GitHub repository name"));

            string changedGitHubToken = EditorGUILayout.PasswordField("GitHub personal access token", gitHubToken);
            if (changedGitHubToken != gitHubToken)
            {
                gitHubToken = changedGitHubToken;
                SchedulePersistence(false, true);
            }

            EditorGUILayout.HelpBox(
                "The GitHub owner and repository are saved in this project's ModVersionSettings asset. API credentials are shared between projects in this user's Unity Editor preferences. The GitHub token needs Contents: write access to each target repository.",
                MessageType.None);
            EditorGUILayout.EndVertical();
        }

        private void DrawPublishButtons(
            int index,
            string displayName,
            string version)
        {
            if (index < 0 || index >= ModVersionSettings.Instance.Mods.Count)
            {
                return;
            }

            ModVersionEntry entry = ModVersionSettings.Instance.Mods[index];
            string generatedZipPath = GetGeneratedZipPath(entry);
            string sites = GetSelectedSiteNames(entry);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(18.0f);
            EditorGUILayout.LabelField(
                File.Exists(generatedZipPath)
                    ? $"Archive: {Path.GetFileName(generatedZipPath)}  →  {sites}"
                    : $"Archive not built: {Path.GetFileName(generatedZipPath)}",
                GUILayout.MinWidth(220.0f));

            GUI.enabled = uploadingModIndex < 0;
            if (GUILayout.Button($"Publish {displayName} v{version}", GUILayout.Width(280.0f)))
            {
                Publish(index);
            }

            GUI.enabled = uploadingModIndex < 0 && entry.PublishesTo(ModHostingSite.Nexus);
            if (GUILayout.Button("Update Nexus meta", GUILayout.Width(140.0f)))
            {
                UpdateNexusMeta(index);
            }

            if (GUILayout.Button("Get Nexus meta", GUILayout.Width(120.0f)))
            {
                GetNexusMeta(index);
            }

            GUI.enabled = true;
            EditorGUILayout.EndHorizontal();

            if (uploadingModIndex == index)
            {
                Rect progressRect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
                EditorGUI.ProgressBar(progressRect, uploadProgress, uploadStatus);
                if (GUILayout.Button("Cancel upload", GUILayout.Width(120.0f)))
                {
                    uploadCancellation.Cancel();
                }
            }
        }

        private void ApplySettingsChanges()
        {
            if (!settingsObject.ApplyModifiedProperties())
            {
                return;
            }

            EditorUtility.SetDirty(ModVersionSettings.Instance);
            SchedulePersistence(true, false);
        }

        private void SchedulePersistence(bool saveSettings, bool saveConnections)
        {
            settingsSavePending |= saveSettings;
            connectionSavePending |= saveConnections;
            persistenceDueTime = EditorApplication.timeSinceStartup + PersistenceDelaySeconds;
        }

        private void SavePendingChanges()
        {
            SavePendingChanges(false);
        }

        private void SavePendingChanges(bool force)
        {
            if (!settingsSavePending && !connectionSavePending)
            {
                return;
            }

            if (!force && EditorApplication.timeSinceStartup < persistenceDueTime)
            {
                return;
            }

            if (settingsSavePending)
            {
                ModVersionSettings.Instance.SaveSettings();
                settingsSavePending = false;
            }

            if (connectionSavePending)
            {
                EditorPrefs.SetString(NexusApiKeyEditorPrefsKey, nexusApiKey);
                EditorPrefs.SetString(GitHubTokenEditorPrefsKey, gitHubToken);
                connectionSavePending = false;
            }
        }

        private async void Publish(int index)
        {
            settingsObject.ApplyModifiedProperties();
            ModVersionEntry entry = ModVersionSettings.Instance.Mods[index];
            string archivePath = GetGeneratedZipPath(entry);
            Pipeline releasePipeline = ModVersionSettings.Instance.ReleasePipeline;
            ModPublishingContext context = new ModPublishingContext(
                entry,
                archivePath,
                entry.ChangeLogForNextPublish,
                nexusApiKey,
                ModVersionSettings.Instance.GitHubOwner,
                ModVersionSettings.Instance.GitHubRepository,
                gitHubToken);
            List<IModPublishingTarget> selectedTargets = GetSelectedTargets(entry);
            if (!TryValidatePublish(context, selectedTargets, releasePipeline, out string error))
            {
                EditorUtility.DisplayDialog(WindowTitle, error, "OK");
                return;
            }

            if (entry.Version.CompareTo(entry.CurrentPublishedVersion) <= 0)
            {
                bool continuePublishing = EditorUtility.DisplayDialog(
                    WindowTitle,
                    $"Version {entry.Version} is lower than or equal to the current published version {entry.CurrentPublishedVersion}.\n\nDo you want to continue?",
                    "Yes",
                    "No");
                if (!continuePublishing)
                {
                    return;
                }
            }

            string version = entry.Version.ToString();
            StringBuilder targetDescription = new StringBuilder();
            foreach (IModPublishingTarget target in selectedTargets)
            {
                targetDescription.Append("\n• ");
                targetDescription.Append(target.Describe(context));
            }

            string buildDescription = releasePipeline == null
                ? string.Empty
                : $"Run '{releasePipeline.name}' to rebuild {entry.Name}. If it succeeds:\n\n";
            bool confirmed = EditorUtility.DisplayDialog(
                "Publish Mod",
                buildDescription + $"Upload '{archivePath}' as {entry.Name} v{version} to:{targetDescription}?",
                "Yes, Publish",
                "Cancel");
            if (!confirmed)
            {
                return;
            }

            uploadingModIndex = index;
            uploadProgress = 0.0f;
            uploadStatus = releasePipeline == null ? "Starting upload..." : "Building release...";
            CancellationTokenSource cancellation = new CancellationTokenSource();
            uploadCancellation = cancellation;
            List<string> successes = new List<string>();
            List<string> failures = new List<string>();
            bool assemblyReloadLocked = false;

            try
            {
                if (releasePipeline != null)
                {
                    IReadOnlyList<string> loggedErrors;
                    try
                    {
                        loggedErrors = await ReleaseBuilder.BuildAsync(releasePipeline, entry.Manifest, archivePath);
                    }
                    catch (Exception exception)
                    {
                        Debug.LogException(exception);
                        EditorUtility.DisplayDialog(
                            WindowTitle,
                            $"Building {entry.Name} {version} failed. Nothing was published.\n\n{exception.Message}",
                            "OK");
                        return;
                    }

                    cancellation.Token.ThrowIfCancellationRequested();
                    if (loggedErrors.Count > 0 && !EditorUtility.DisplayDialog(
                            WindowTitle,
                            $"{entry.Name} {version} was built, but {loggedErrors.Count} different error(s) were logged to the Console during the build. The archive may contain old or missing files.\n\nFirst error:\n{loggedErrors[0]}\n\nDo you want to publish it?",
                            "Publish Anyway",
                            "Stop"))
                    {
                        return;
                    }
                }

                // ThunderKit can recompile all scripts after a build, and the resulting reload would silently kill the upload
                EditorApplication.LockReloadAssemblies();
                assemblyReloadLocked = true;

                for (int targetIndex = 0; targetIndex < selectedTargets.Count; targetIndex++)
                {
                    IModPublishingTarget target = selectedTargets[targetIndex];
                    int capturedTargetIndex = targetIndex;
                    Progress<UploadProgress> progress = new Progress<UploadProgress>(value =>
                        UpdateUploadProgress(value, target.DisplayName, capturedTargetIndex, selectedTargets.Count));
                    try
                    {
                        ModPublishingResult result = await target.PublishAsync(
                            context,
                            progress,
                            cancellation.Token);
                        successes.Add($"{target.DisplayName}: {result.Message}");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        Debug.LogException(exception);
                        failures.Add($"{target.DisplayName}: {exception.Message}");
                    }
                }

                if (failures.Count == 0)
                {
                    entry.CurrentPublishedVersion.Set(entry.Version);

                    // Keep any text entered while the upload was running, as it has not been published
                    if (entry.ChangeLogForNextPublish == context.Changelog)
                    {
                        entry.ClearChangeLogForNextPublish();
                        clearTextFocus = true;
                    }

                    ModVersionSettings.Instance.SaveSettings();
                    settingsObject.Update();
                }

                string heading = failures.Count == 0
                    ? $"Published {entry.Name} {version} successfully."
                    : $"Publishing {entry.Name} {version} completed with errors.";
                string details = string.Join("\n", successes.ToArray());
                if (failures.Count > 0)
                {
                    details += (details.Length == 0 ? string.Empty : "\n\n") +
                               "Failed:\n" + string.Join("\n", failures.ToArray());
                }

                EditorUtility.DisplayDialog(WindowTitle, heading + "\n\n" + details, "OK");
            }
            catch (OperationCanceledException)
            {
                Debug.LogWarning($"Publishing {entry.Name} was cancelled.");
            }
            finally
            {
                if (assemblyReloadLocked)
                {
                    EditorApplication.UnlockReloadAssemblies();
                }

                cancellation.Dispose();
                if (uploadCancellation == cancellation)
                {
                    uploadCancellation = null;
                }

                uploadingModIndex = -1;
                Repaint();
            }
        }

        private async void UpdateNexusMeta(int index)
        {
            settingsObject.ApplyModifiedProperties();
            ModVersionEntry entry = ModVersionSettings.Instance.Mods[index];
            NexusModPublishingTarget target = new NexusModPublishingTarget();
            if (!target.TryValidatePageUpdate(entry, nexusApiKey, out string error))
            {
                EditorUtility.DisplayDialog(WindowTitle, error, "OK");
                return;
            }

            bool confirmed = EditorUtility.DisplayDialog(
                "Update Nexus Meta",
                $"Replace the text on the Nexus page for {entry.Name}?\n\n{target.DescribePageUpdate(entry)}",
                "Yes, Update",
                "Cancel");
            if (!confirmed)
            {
                return;
            }

            uploadingModIndex = index;
            uploadProgress = 0.0f;
            uploadStatus = "Starting update...";
            CancellationTokenSource cancellation = new CancellationTokenSource();
            uploadCancellation = cancellation;

            try
            {
                Progress<UploadProgress> progress = new Progress<UploadProgress>(value =>
                    UpdateUploadProgress(value, target.DisplayName, 0, 1));
                await target.UpdatePageAsync(entry, nexusApiKey, progress, cancellation.Token);
                EditorUtility.DisplayDialog(WindowTitle, $"Updated the Nexus page for {entry.Name}.", "OK");
            }
            catch (OperationCanceledException)
            {
                Debug.LogWarning($"Updating the Nexus page for {entry.Name} was cancelled.");
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                EditorUtility.DisplayDialog(
                    WindowTitle,
                    $"Updating the Nexus page for {entry.Name} failed.\n\n{exception.Message}",
                    "OK");
            }
            finally
            {
                cancellation.Dispose();
                if (uploadCancellation == cancellation)
                {
                    uploadCancellation = null;
                }

                uploadingModIndex = -1;
                Repaint();
            }
        }

        private async void GetNexusMeta(int index)
        {
            settingsObject.ApplyModifiedProperties();
            ModVersionEntry entry = ModVersionSettings.Instance.Mods[index];
            NexusModPublishingTarget target = new NexusModPublishingTarget();
            if (!target.TryValidatePageDownload(entry, nexusApiKey, out string error))
            {
                EditorUtility.DisplayDialog(WindowTitle, error, "OK");
                return;
            }

            uploadingModIndex = index;
            uploadProgress = 0.5f;
            uploadStatus = "Getting Nexus mod page...";
            CancellationTokenSource cancellation = new CancellationTokenSource();
            uploadCancellation = cancellation;

            try
            {
                NexusModPageText pageText = await target.GetPageTextAsync(entry, nexusApiKey, cancellation.Token);
                SaveNexusMeta(entry, pageText);
            }
            catch (OperationCanceledException)
            {
                Debug.LogWarning($"Getting the Nexus page for {entry.Name} was cancelled.");
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                EditorUtility.DisplayDialog(
                    WindowTitle,
                    $"Getting the Nexus page for {entry.Name} failed.\n\n{exception.Message}",
                    "OK");
            }
            finally
            {
                cancellation.Dispose();
                if (uploadCancellation == cancellation)
                {
                    uploadCancellation = null;
                }

                uploadingModIndex = -1;
                Repaint();
            }
        }

        private void SaveNexusMeta(ModVersionEntry entry, NexusModPageText pageText)
        {
            string path = NexusModPublishingTarget.GetDescriptionSavePath(entry);
            string currentShortDescription = entry.NexusMods.ShortDescription ?? string.Empty;
            string currentDescription = File.Exists(path)
                ? File.ReadAllText(path).Replace("\r\n", "\n")
                : string.Empty;

            // Text that is blank on Nexus does not replace the mod's own text
            bool saveShortDescription = !string.IsNullOrWhiteSpace(pageText.ShortDescription) &&
                                        pageText.ShortDescription != currentShortDescription;
            bool saveDescription = !string.IsNullOrWhiteSpace(pageText.Description) &&
                                   pageText.Description != currentDescription;
            if (!saveShortDescription && !saveDescription)
            {
                SetDescriptionFileIfEmpty(entry, path);
                EditorUtility.DisplayDialog(WindowTitle, $"Nexus has no different text for {entry.Name}.", "OK");
                return;
            }

            string replaced = string.Empty;
            if (saveShortDescription && !string.IsNullOrWhiteSpace(currentShortDescription))
            {
                replaced += "\n• Short Description";
            }

            if (saveDescription && !string.IsNullOrWhiteSpace(currentDescription))
            {
                replaced += $"\n• {path}";
            }

            if (replaced.Length > 0 && !EditorUtility.DisplayDialog(
                    "Get Nexus Meta",
                    $"The text on Nexus for {entry.Name} is different. Replace your local text in:\n{replaced}\n\nThis cannot be undone.",
                    "Yes, Replace",
                    "Cancel"))
            {
                return;
            }

            string saved = string.Empty;
            if (saveDescription)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, pageText.Description.Replace("\n", Environment.NewLine));
                AssetDatabase.ImportAsset(path);
                saved += $"\n• {path}";
            }

            if (saveShortDescription)
            {
                entry.NexusMods.ShortDescription = pageText.ShortDescription;
                clearTextFocus = true;
                ModVersionSettings.Instance.SaveSettings();
                settingsObject.Update();
                saved += "\n• Short Description";
            }

            SetDescriptionFileIfEmpty(entry, path);
            EditorUtility.DisplayDialog(WindowTitle, $"Updated from the Nexus page for {entry.Name}:\n{saved}", "OK");
        }

        private void SetDescriptionFileIfEmpty(ModVersionEntry entry, string path)
        {
            if (entry.NexusMods.DescriptionFile != null || !File.Exists(path))
            {
                return;
            }

            entry.NexusMods.DescriptionFile = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            ModVersionSettings.Instance.SaveSettings();
            settingsObject.Update();
        }

        private void UpdateUploadProgress(
            UploadProgress progress,
            string targetName,
            int targetIndex,
            int targetCount)
        {
            uploadProgress = (targetIndex + progress.Progress) / targetCount;
            uploadStatus = $"{targetName}: {progress.Status}";
            Repaint();
        }

        private static bool TryValidatePublish(
            ModPublishingContext context,
            IReadOnlyList<IModPublishingTarget> selectedTargets,
            Pipeline releasePipeline,
            out string error)
        {
            error = null;
            if (selectedTargets.Count == 0)
            {
                error = "Check at least one Publishing Site for this mod.";
                return false;
            }

            if (context.Entry.Manifest == null || context.Entry.Manifest.Identity == null ||
                string.IsNullOrWhiteSpace(context.Entry.Manifest.Identity.Name))
            {
                error = "Assign a valid ThunderKit Manifest so the generated archive can be located.";
                return false;
            }

            if (releasePipeline == null && !File.Exists(context.ArchivePath))
            {
                error = $"The generated archive does not exist:\n{context.ArchivePath}\n\nRun the ThunderKit build/deploy pipeline first, or set a Release Pipeline.";
                return false;
            }

            if (releasePipeline != null && !ReleaseBuilder.CanBuild(releasePipeline, out error))
            {
                return false;
            }

            foreach (IModPublishingTarget target in selectedTargets)
            {
                if (!target.TryValidate(context, out string targetError))
                {
                    error = $"{target.DisplayName}: {targetError}";
                    return false;
                }
            }

            return true;
        }

        private List<IModPublishingTarget> GetSelectedTargets(ModVersionEntry entry)
        {
            List<IModPublishingTarget> selected = new List<IModPublishingTarget>();
            foreach (IModPublishingTarget target in publishingTargets)
            {
                if (entry.PublishesTo(target.Site))
                {
                    selected.Add(target);
                }
            }

            return selected;
        }

        private string GetSelectedSiteNames(ModVersionEntry entry)
        {
            List<IModPublishingTarget> selected = GetSelectedTargets(entry);
            if (selected.Count == 0)
            {
                return "No sites selected";
            }

            string[] names = new string[selected.Count];
            for (int index = 0; index < selected.Count; index++)
            {
                names[index] = selected[index].DisplayName;
            }

            return string.Join(", ", names);
        }

        private static string GetGeneratedZipPath(ModVersionEntry entry)
        {
            string manifestName = entry.Manifest == null || entry.Manifest.Identity == null
                ? entry.Name
                : entry.Manifest.Identity.Name;
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.GetFullPath(Path.Combine(projectRoot, StagingArchiveFolder, manifestName + ".zip"));
        }

        private void BumpVersion(int index, VersionComponent component)
        {
            settingsObject.ApplyModifiedProperties();
            ModVersionEntry entry = ModVersionSettings.Instance.Mods[index];

            if (!TryValidateEntry(entry, out string pluginPath, out string error))
            {
                EditorUtility.DisplayDialog(WindowTitle, error, "OK");
                return;
            }

            Undo.RecordObject(ModVersionSettings.Instance, $"Bump {entry.Name} {component} version");
            Undo.RecordObject(entry.Manifest.Identity, $"Update {entry.Name} manifest version");

            IncrementVersion(entry.Version, component);
            string newVersion = entry.Version.ToString();
            string source = File.ReadAllText(pluginPath);
            string updatedSource = Regex.Replace(
                source,
                VersionConstantPattern,
                match => match.Groups["prefix"].Value + newVersion + match.Groups["suffix"].Value,
                RegexOptions.CultureInvariant);

            File.WriteAllText(pluginPath, updatedSource);
            entry.Manifest.Identity.Version = newVersion;
            EditorUtility.SetDirty(entry.Manifest.Identity);
            ModVersionSettings.Instance.SaveSettings();
            AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(entry.PluginScript));
            AssetDatabase.SaveAssets();
            settingsObject.Update();

            Debug.Log($"Updated {entry.Name} to version {newVersion}.");
        }

        private static bool TryValidateEntry(ModVersionEntry entry, out string pluginPath, out string error)
        {
            pluginPath = null;
            error = null;

            if (entry.PluginScript == null)
            {
                error = "Assign the plugin script before changing its version.";
                return false;
            }

            string assetPath = AssetDatabase.GetAssetPath(entry.PluginScript);
            pluginPath = Path.GetFullPath(assetPath);
            string source = File.ReadAllText(pluginPath);
            Type pluginType = entry.PluginScript.GetClass();
            bool isBaseUnityPlugin = pluginType != null && InheritsFromBaseUnityPlugin(pluginType);
            if (!isBaseUnityPlugin && !Regex.IsMatch(
                    source,
                    BaseUnityPluginClassPattern,
                    RegexOptions.CultureInvariant))
            {
                error = "The assigned script must contain a class derived from BaseUnityPlugin.";
                return false;
            }

            if (entry.Manifest == null || entry.Manifest.Identity == null)
            {
                error = "Assign a valid ThunderKit Manifest with an identity before changing its version.";
                return false;
            }

            MatchCollection matches = Regex.Matches(source, VersionConstantPattern, RegexOptions.CultureInvariant);
            if (matches.Count != 1)
            {
                error = matches.Count == 0
                    ? "The plugin script does not contain a VersionString constant."
                    : "The plugin script contains more than one VersionString constant.";
                return false;
            }

            return true;
        }

        private static bool InheritsFromBaseUnityPlugin(Type pluginType)
        {
            Type currentType = pluginType.BaseType;
            while (currentType != null)
            {
                if (currentType.FullName == "BepInEx.BaseUnityPlugin")
                {
                    return true;
                }

                currentType = currentType.BaseType;
            }

            return false;
        }

        private static void IncrementVersion(ModVersion version, VersionComponent component)
        {
            switch (component)
            {
                case VersionComponent.Major:
                    version.IncrementMajor();
                    break;
                case VersionComponent.Minor:
                    version.IncrementMinor();
                    break;
                case VersionComponent.Patch:
                    version.IncrementPatch();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(component), component, null);
            }
        }

        private static string GetVersionString(SerializedProperty versionProperty)
        {
            int major = versionProperty.FindPropertyRelative("major").intValue;
            int minor = versionProperty.FindPropertyRelative("minor").intValue;
            int patch = versionProperty.FindPropertyRelative("patch").intValue;
            return $"{major}.{minor}.{patch}";
        }
    }
}
