using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ThunderKit.Core.Manifests;
using ThunderKit.Core.Pipelines;
using UnityEditor;
using UnityEngine;

namespace DaftAppleGames.Editor.ModPublisher
{
    /// <summary>
    /// Runs a ThunderKit pipeline to create a mod's release archive
    /// </summary>
    public static class ReleaseBuilder
    {
        /// <summary>
        /// Checks that the editor and the pipeline are ready to start a build
        /// </summary>
        public static bool CanBuild(Pipeline pipeline, out string error)
        {
            error = null;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                error = "Unity is compiling scripts or importing assets. Wait for it to finish, then try again.";
            }
            else if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                error = "Exit Play mode before building the release.";
            }
            else if (pipeline.Logger)
            {
                error = $"The '{pipeline.name}' pipeline is already running. Wait for it to finish, then try again.";
            }

            return error == null;
        }

        /// <summary>
        /// Builds the archive, throwing an exception unless the pipeline succeeds and creates a new one.
        /// Returns any errors logged to the Console during the build, which may not have stopped the pipeline
        /// </summary>
        public static async Task<IReadOnlyList<string>> BuildAsync(
            Pipeline pipeline,
            Manifest manifest,
            string archivePath)
        {
            // Checked again as the editor may have started compiling while the confirmation was open
            if (!CanBuild(pipeline, out string error))
            {
                throw new InvalidOperationException(error);
            }

            // An archive from an earlier build must never be mistaken for this one
            if (File.Exists(archivePath))
            {
                File.Delete(archivePath);
            }

            // Some jobs, such as asset bundle builds, only report failures to the Console
            List<string> loggedErrors = new List<string>();
            Application.LogCallback recordError = (message, stackTrace, type) =>
            {
                if (type != LogType.Warning && type != LogType.Log && !loggedErrors.Contains(message))
                {
                    loggedErrors.Add(message);
                }
            };

            // ThunderKit hides exceptions from the caller unless the pipeline already has a log
            PipelineLog log = PipelineLog.CreateLog(pipeline);
            string logDescription = $"\n\nSee the pipeline log for details:\n{AssetDatabase.GetAssetPath(log)}";
            pipeline.Logger = log;
            Application.logMessageReceived += recordError;
            try
            {
                await Pipeline.RunPipelineWithManifest(pipeline, manifest);
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(exception.Message + logDescription, exception);
            }
            finally
            {
                Application.logMessageReceived -= recordError;
            }

            if (!File.Exists(archivePath))
            {
                throw new FileNotFoundException(
                    $"The pipeline finished without creating the archive:\n{archivePath}{logDescription}");
            }

            return loggedErrors;
        }
    }
}
