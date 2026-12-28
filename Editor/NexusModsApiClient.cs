using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DaftAppleGames.Editor.ModPublisher
{
    public sealed class NexusModPageText
    {
        public NexusModPageText(string shortDescription, string description)
        {
            ShortDescription = shortDescription;
            Description = description;
        }

        public string ShortDescription { get; }
        public string Description { get; }
    }

    public sealed class NexusModsApiClient : IDisposable
    {
        private const string ApiBaseUrl = "https://api.nexusmods.com/v3";
        // The v3 API does not return a mod's short description
        private const string GraphQlUrl = "https://api.nexusmods.com/v2/graphql";
        private const string ModPageTextQuery =
            "query($ids:[CompositeDomainWithIdInput!]!){legacyModsByDomain(ids:$ids){nodes{summary description}}}";
        private const int MaximumUploadPollAttempts = 60;
        private const int UploadPollDelayMilliseconds = 2000;

        private readonly HttpClient apiClient;
        private readonly HttpClient uploadClient;

        /// <summary>
        /// Creates a Nexus Mods v3 API client using the supplied personal API key
        /// </summary>
        public NexusModsApiClient(string apiKey, HttpMessageHandler handler = null)
        {
            apiClient = handler == null ? new HttpClient() : new HttpClient(handler);
            apiClient.DefaultRequestHeaders.Add("apikey", apiKey);
            apiClient.DefaultRequestHeaders.Add("User-Agent", "DaftAppleModTools-UnityEditor");
            uploadClient = handler == null ? new HttpClient() : new HttpClient(handler);
        }

        /// <summary>
        /// Uploads an archive and creates a file when no Group ID is configured, or a new version otherwise.
        /// Returns the new file ID or version ID respectively. Invokes onFileCreated before adding the changelog.
        /// Any supplied short description or BBCode page description is applied to the mod page before uploading.
        /// </summary>
        public async Task<string> UploadNewVersionAsync(
            NexusModsUploadOptions options,
            string zipFilePath,
            string version,
            string changelog,
            IProgress<UploadProgress> progress,
            CancellationToken cancellationToken,
            Action onFileCreated = null,
            string pageDescription = null)
        {
            FileInfo fileInfo = new FileInfo(zipFilePath);
            bool creatingFile = string.IsNullOrWhiteSpace(options.FileGroupId);
            bool updatingModPage = !string.IsNullOrWhiteSpace(options.ShortDescription) ||
                                   !string.IsNullOrWhiteSpace(pageDescription);
            string globalModId = null;
            if (creatingFile || updatingModPage || !string.IsNullOrWhiteSpace(changelog))
            {
                progress.Report(new UploadProgress(0.01f, "Resolving Nexus mod..."));
                globalModId = await ResolveGlobalModIdAsync(
                    options.GameDomain,
                    options.GameScopedModId,
                    cancellationToken);
            }

            if (updatingModPage)
            {
                progress.Report(new UploadProgress(0.015f, "Updating Nexus mod page..."));
                await UpdateModPageAsync(
                    globalModId,
                    options.ShortDescription,
                    pageDescription,
                    cancellationToken);
            }

            progress.Report(new UploadProgress(0.02f, "Creating multipart upload..."));

            JObject createUploadBody = new JObject
            {
                ["filename"] = fileInfo.Name,
                ["size_bytes"] = fileInfo.Length.ToString()
            };
            JObject createUploadResponse = await SendApiRequestAsync(
                HttpMethod.Post,
                "/uploads/multipart",
                createUploadBody,
                cancellationToken);
            JObject uploadData = RequireObject(createUploadResponse, "data");
            string uploadId = RequireString(uploadData, "id");
            JArray partUrls = RequireArray(uploadData, "part_presigned_urls");
            int partSize = RequireInt(uploadData, "part_size_bytes");
            string completeUrl = RequireString(uploadData, "complete_presigned_url");

            List<string> etags = await UploadPartsAsync(
                zipFilePath,
                partUrls,
                partSize,
                progress,
                cancellationToken);

            progress.Report(new UploadProgress(0.72f, "Completing multipart upload..."));
            await CompleteMultipartUploadAsync(completeUrl, etags, cancellationToken);

            progress.Report(new UploadProgress(0.76f, "Finalising upload..."));
            JObject finaliseResponse = await SendApiRequestAsync(
                HttpMethod.Post,
                $"/uploads/{Uri.EscapeDataString(uploadId)}/finalise",
                null,
                cancellationToken);

            JObject finalisedUpload = RequireObject(finaliseResponse, "data");
            if (RequireString(finalisedUpload, "state") != "available")
            {
                await WaitForUploadAsync(uploadId, progress, cancellationToken);
            }

            progress.Report(new UploadProgress(0.92f,
                creatingFile ? "Creating Nexus file..." : "Creating Nexus file version..."));
            JObject createVersionBody = new JObject
            {
                ["upload_id"] = uploadId,
                ["name"] = string.IsNullOrWhiteSpace(options.DisplayName) ? fileInfo.Name : options.DisplayName,
                ["description"] = NullIfEmpty(options.Description),
                ["version"] = version,
                ["file_category"] = string.IsNullOrWhiteSpace(options.FileCategory) ? "main" : options.FileCategory,
                ["primary_mod_manager_download"] = options.PrimaryModManagerDownload,
                ["allow_mod_manager_download"] = options.AllowModManagerDownload,
                ["show_requirements_pop_up"] = options.ShowRequirementsPopup,
                ["update_mod_version"] = options.UpdateModVersion
            };
            if (creatingFile)
            {
                createVersionBody["mod_id"] = globalModId;
            }
            else
            {
                createVersionBody["archive_existing_file"] = options.ArchiveExistingVersion;
            }

            JObject versionResponse = await SendApiRequestAsync(
                HttpMethod.Post,
                creatingFile ? "/mod-files" : $"/mod-files/{Uri.EscapeDataString(options.FileGroupId)}/versions",
                createVersionBody,
                cancellationToken);
            JObject versionData = RequireObject(versionResponse, "data");
            string identifier;
            if (creatingFile)
            {
                identifier = RequireString(versionData, "id");
                options.FileGroupId = identifier;
                onFileCreated?.Invoke();
            }
            else
            {
                JObject versionObject = RequireObject(versionData, "version");
                identifier = RequireString(versionObject, "id");
            }

            if (!string.IsNullOrWhiteSpace(changelog))
            {
                progress.Report(new UploadProgress(0.97f, "Adding changelog..."));
                JObject changelogBody = new JObject
                {
                    ["version"] = version,
                    ["changelog"] = changelog
                };
                await SendApiRequestAsync(
                    HttpMethod.Post,
                    $"/mods/{Uri.EscapeDataString(globalModId)}/changelogs",
                    changelogBody,
                    cancellationToken);
            }

            progress.Report(new UploadProgress(1.0f, "Upload complete."));
            return identifier;
        }

        private async Task<string> ResolveGlobalModIdAsync(
            string gameDomain,
            string gameScopedModId,
            CancellationToken cancellationToken)
        {
            JObject response = await SendApiRequestAsync(
                HttpMethod.Get,
                $"/games/{Uri.EscapeDataString(gameDomain)}/mods/{Uri.EscapeDataString(gameScopedModId)}",
                null,
                cancellationToken);
            JObject data = RequireObject(response, "data");
            return RequireString(data, "id");
        }

        /// <summary>
        /// Updates the mod page's short description and BBCode description without uploading a file.
        /// Blank values are left unchanged on the page.
        /// </summary>
        public async Task UpdateModPageAsync(
            NexusModsUploadOptions options,
            string pageDescription,
            IProgress<UploadProgress> progress,
            CancellationToken cancellationToken)
        {
            progress.Report(new UploadProgress(0.1f, "Resolving Nexus mod..."));
            string globalModId = await ResolveGlobalModIdAsync(
                options.GameDomain,
                options.GameScopedModId,
                cancellationToken);
            progress.Report(new UploadProgress(0.5f, "Updating Nexus mod page..."));
            await UpdateModPageAsync(
                globalModId,
                options.ShortDescription,
                pageDescription,
                cancellationToken);
            progress.Report(new UploadProgress(1.0f, "Update complete."));
        }

        /// <summary>
        /// Gets the mod page's current short description and BBCode description source
        /// </summary>
        public async Task<NexusModPageText> GetModPageTextAsync(
            string gameDomain,
            int gameScopedModId,
            CancellationToken cancellationToken)
        {
            JObject body = new JObject
            {
                ["query"] = ModPageTextQuery,
                ["variables"] = new JObject
                {
                    ["ids"] = new JArray(new JObject
                    {
                        ["gameDomain"] = gameDomain,
                        ["modId"] = gameScopedModId
                    })
                }
            };
            using (StringContent content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await apiClient.PostAsync(GraphQlUrl, content, cancellationToken))
            {
                await EnsureSuccessAsync(response, "get the Nexus mod page text");
                JObject json = JObject.Parse(await response.Content.ReadAsStringAsync());
                if (json["errors"] is JArray errors && errors.Count > 0)
                {
                    throw new InvalidOperationException(
                        $"Nexus could not return the mod page text: {errors[0].Value<string>("message")}");
                }

                JArray nodes = RequireArray(RequireObject(RequireObject(json, "data"), "legacyModsByDomain"), "nodes");
                if (nodes.Count == 0)
                {
                    throw new InvalidOperationException($"Nexus did not find mod {gameScopedModId} in '{gameDomain}'.");
                }

                return new NexusModPageText(
                    DecodePageText(nodes[0].Value<string>("summary")),
                    DecodePageText(nodes[0].Value<string>("description")));
            }
        }

        // Nexus stores page text with HTML entities and a <br /> after each line break,
        // or after two line breaks where the text was submitted with a CRLF
        private static string DecodePageText(string text) =>
            WebUtility.HtmlDecode(Regex.Replace(text ?? string.Empty, "[\\r\\n]*<br ?/?>", "\n"));

        private async Task UpdateModPageAsync(
            string globalModId,
            string shortDescription,
            string pageDescription,
            CancellationToken cancellationToken)
        {
            // Nexus leaves omitted fields unchanged and rejects blank ones
            JObject body = new JObject();
            if (!string.IsNullOrWhiteSpace(shortDescription))
            {
                body["summary"] = shortDescription;
            }

            if (!string.IsNullOrWhiteSpace(pageDescription))
            {
                // Nexus stores a CRLF as two line breaks
                body["description"] = pageDescription.Replace("\r\n", "\n");
            }

            await SendApiRequestAsync(
                new HttpMethod("PATCH"),
                $"/mods/{Uri.EscapeDataString(globalModId)}",
                body,
                cancellationToken);
        }

        /// <summary>
        /// Releases the HTTP resources used by the Nexus Mods client
        /// </summary>
        public void Dispose()
        {
            apiClient.Dispose();
            uploadClient.Dispose();
        }

        private async Task<List<string>> UploadPartsAsync(
            string filePath,
            JArray partUrls,
            int partSize,
            IProgress<UploadProgress> progress,
            CancellationToken cancellationToken)
        {
            List<string> etags = new List<string>(partUrls.Count);
            byte[] buffer = new byte[partSize];

            using (FileStream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                for (int index = 0; index < partUrls.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int bytesRead = await ReadPartAsync(stream, buffer, cancellationToken);
                    ByteArrayContent content = new ByteArrayContent(buffer, 0, bytesRead);
                    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, partUrls[index].Value<string>()))
                    {
                        request.Content = content;
                        using (HttpResponseMessage response = await uploadClient.SendAsync(request, cancellationToken))
                        {
                            await EnsureSuccessAsync(response, "upload file part");
                            string etag = response.Headers.ETag == null
                                ? null
                                : response.Headers.ETag.Tag.Trim('"');
                            if (string.IsNullOrEmpty(etag))
                            {
                                throw new InvalidOperationException($"Nexus upload part {index + 1} did not return an ETag.");
                            }

                            etags.Add(etag);
                        }
                    }

                    float uploadProgress = 0.05f + (0.65f * (index + 1) / partUrls.Count);
                    progress.Report(new UploadProgress(
                        uploadProgress,
                        $"Uploaded part {index + 1} of {partUrls.Count}..."));
                }
            }

            return etags;
        }

        private async Task CompleteMultipartUploadAsync(
            string completeUrl,
            IReadOnlyList<string> etags,
            CancellationToken cancellationToken)
        {
            StringBuilder xmlBuilder = new StringBuilder("<CompleteMultipartUpload>");
            for (int index = 0; index < etags.Count; index++)
            {
                xmlBuilder.Append("<Part><PartNumber>");
                xmlBuilder.Append(index + 1);
                xmlBuilder.Append("</PartNumber><ETag>");
                xmlBuilder.Append(etags[index]);
                xmlBuilder.Append("</ETag></Part>");
            }

            xmlBuilder.Append("</CompleteMultipartUpload>");
            using (StringContent content = new StringContent(xmlBuilder.ToString(), Encoding.UTF8, "application/xml"))
            using (HttpResponseMessage response = await uploadClient.PostAsync(completeUrl, content, cancellationToken))
            {
                await EnsureSuccessAsync(response, "complete multipart upload");
            }
        }

        private async Task WaitForUploadAsync(
            string uploadId,
            IProgress<UploadProgress> progress,
            CancellationToken cancellationToken)
        {
            string lastState = "unknown";
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(MaximumUploadPollAttempts * UploadPollDelayMilliseconds);
                try
                {
                    for (int attempt = 0; attempt < MaximumUploadPollAttempts; attempt++)
                    {
                        progress.Report(new UploadProgress(0.80f,
                            $"Checking Nexus upload readiness ({attempt + 1}/{MaximumUploadPollAttempts}, last state: {lastState})..."));
                        JObject response = await SendApiRequestAsync(
                            HttpMethod.Get,
                            $"/uploads/{Uri.EscapeDataString(uploadId)}",
                            null,
                            timeout.Token);
                        JObject data = RequireObject(response, "data");
                        lastState = RequireString(data, "state");
                        if (lastState == "available")
                        {
                            return;
                        }

                        progress.Report(new UploadProgress(0.80f,
                            $"Waiting for Nexus upload readiness (state: {lastState}, check {attempt + 1}/{MaximumUploadPollAttempts})..."));
                        await Task.Delay(UploadPollDelayMilliseconds, timeout.Token);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"Nexus upload {uploadId} was not ready within two minutes. Last reported state: {lastState}.");
                }
            }

            throw new TimeoutException(
                $"Nexus upload {uploadId} did not become ready. Last reported state: {lastState}.");
        }

        private async Task<JObject> SendApiRequestAsync(
            HttpMethod method,
            string path,
            JObject body,
            CancellationToken cancellationToken)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, ApiBaseUrl + path))
            {
                if (body != null)
                {
                    request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                }

                using (HttpResponseMessage response = await apiClient.SendAsync(request, cancellationToken))
                {
                    await EnsureSuccessAsync(response, $"call {path}");
                    string json = await response.Content.ReadAsStringAsync();
                    return string.IsNullOrWhiteSpace(json) ? new JObject() : JObject.Parse(json);
                }
            }
        }

        private static async Task EnsureSuccessAsync(HttpResponseMessage response, string operation)
        {
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            string responseText = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException(
                $"Failed to {operation}: {(int)response.StatusCode} {response.ReasonPhrase}. {responseText}");
        }

        private static async Task<int> ReadPartAsync(
            Stream stream,
            byte[] buffer,
            CancellationToken cancellationToken)
        {
            int totalBytesRead = 0;
            while (totalBytesRead < buffer.Length)
            {
                int bytesRead = await stream.ReadAsync(
                    buffer,
                    totalBytesRead,
                    buffer.Length - totalBytesRead,
                    cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                totalBytesRead += bytesRead;
            }

            return totalBytesRead;
        }

        private static JToken NullIfEmpty(string value) =>
            string.IsNullOrWhiteSpace(value) ? JValue.CreateNull() : new JValue(value);

        private static JObject RequireObject(JObject parent, string propertyName)
        {
            JObject value = parent[propertyName] as JObject;
            if (value == null)
            {
                throw new InvalidOperationException($"Nexus response did not contain '{propertyName}'.");
            }

            return value;
        }

        private static JArray RequireArray(JObject parent, string propertyName)
        {
            JArray value = parent[propertyName] as JArray;
            if (value == null)
            {
                throw new InvalidOperationException($"Nexus response did not contain '{propertyName}'.");
            }

            return value;
        }

        private static string RequireString(JObject parent, string propertyName)
        {
            string value = parent.Value<string>(propertyName);
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException($"Nexus response did not contain '{propertyName}'.");
            }

            return value;
        }

        private static int RequireInt(JObject parent, string propertyName)
        {
            int? value = parent.Value<int?>(propertyName);
            if (!value.HasValue || value.Value <= 0)
            {
                throw new InvalidOperationException($"Nexus response did not contain a valid '{propertyName}'.");
            }

            return value.Value;
        }
    }
}
