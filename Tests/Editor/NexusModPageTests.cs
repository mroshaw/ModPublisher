using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Newtonsoft.Json.Linq;

namespace DaftAppleGames.Editor.ModPublisher.Tests
{
    public sealed class NexusModPageTests
    {
        private string archivePath;

        [SetUp]
        public void SetUp()
        {
            archivePath = Path.GetTempFileName();
            File.WriteAllText(archivePath, "archive contents");
        }

        [TearDown]
        public void TearDown() => File.Delete(archivePath);

        [TestCase("Assets/Mods/CuddleCam_SN/Manifest.asset", "Assets/Mods/CuddleCam_SN/media/NexusDescription.txt")]
        [TestCase("Assets/Mods/CuddleCam_SN/Scripts/Plugin.cs", "Assets/Mods/CuddleCam_SN/media/NexusDescription.txt")]
        [TestCase("Assets/Mods/Manifest.asset", null)]
        [TestCase("Assets/ThunderKitSettings/Manifest.asset", null)]
        [TestCase("", null)]
        public void DefaultDescriptionFileIsInModMediaFolder(string assetPath, string expected)
        {
            Assert.AreEqual(expected, NexusModPublishingTarget.GetDefaultDescriptionFilePath(assetPath));
        }

        [Test]
        public async Task PageTextIsUpdatedWithSingleLineBreaksBeforeUploading()
        {
            JObject body = await PublishAndCapturePageUpdate("Short text", "[b]Bold[/b]\r\n[list][*]One[/list]");

            Assert.AreEqual("Short text", (string)body["summary"]);
            Assert.AreEqual("[b]Bold[/b]\n[list][*]One[/list]", (string)body["description"]);
        }

        [Test]
        public async Task BlankPageTextIsOmittedSoNexusKeepsIt()
        {
            JObject body = await PublishAndCapturePageUpdate("Short text", null);
            Assert.IsNull(body["description"]);

            body = await PublishAndCapturePageUpdate(string.Empty, "[b]Bold[/b]");
            Assert.IsNull(body["summary"]);
        }

        [Test]
        public async Task PageIsNotUpdatedWhenNoPageTextIsProvided()
        {
            int requests = 0;
            using (NexusModsApiClient client = new NexusModsApiClient("test-key", new TestHandler(request =>
                   {
                       requests++;
                       StringAssert.EndsWith("/uploads/multipart", request.RequestUri.AbsoluteUri);
                       return Response(HttpStatusCode.Forbidden, "Stop here");
                   })))
            {
                await PublishExpectingFailure(client, string.Empty, null);
                Assert.AreEqual(1, requests);
            }
        }

        [Test]
        public async Task PageUpdateFailureStopsUpload()
        {
            int requests = 0;
            using (NexusModsApiClient client = new NexusModsApiClient("test-key", new TestHandler(request =>
                       ++requests == 1
                           ? Response(HttpStatusCode.OK, "{\"data\":{\"id\":\"987\"}}")
                           : Response(HttpStatusCode.Forbidden, "Not on the mod's team"))))
            {
                HttpRequestException exception = await PublishExpectingFailure(client, "Short text", null);
                StringAssert.Contains("Not on the mod's team", exception.Message);
                Assert.AreEqual(2, requests);
            }
        }

        [Test]
        public async Task MetaUpdateChangesPageTextWithoutUploading()
        {
            int requests = 0;
            NexusModsUploadOptions options = new NexusModsUploadOptions();
            SetField(options, "gameScopedModId", "123");
            SetField(options, "shortDescription", "Short text");
            using (NexusModsApiClient client = new NexusModsApiClient("test-key", new TestHandler(request =>
                   {
                       if (++requests == 1)
                       {
                           return Response(HttpStatusCode.OK, "{\"data\":{\"id\":\"987\"}}");
                       }

                       Assert.AreEqual("PATCH", request.Method.Method);
                       Assert.AreEqual("https://api.nexusmods.com/v3/mods/987", request.RequestUri.AbsoluteUri);
                       JObject body = JObject.Parse(request.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                       Assert.AreEqual("Short text", (string)body["summary"]);
                       Assert.AreEqual("[b]Bold[/b]", (string)body["description"]);
                       return Response(HttpStatusCode.NoContent, "");
                   })))
            {
                await client.UpdateModPageAsync(options, "[b]Bold[/b]", new Progress<UploadProgress>(),
                    CancellationToken.None);
                Assert.AreEqual(2, requests);
            }
        }

        [Test]
        public async Task PageTextIsReturnedAsBBCodeSource()
        {
            using (NexusModsApiClient client = new NexusModsApiClient("test-key", new TestHandler(request =>
                   {
                       Assert.AreEqual("https://api.nexusmods.com/v2/graphql", request.RequestUri.AbsoluteUri);
                       JObject body = JObject.Parse(request.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                       Assert.AreEqual("subnautica", (string)body["variables"]["ids"][0]["gameDomain"]);
                       Assert.AreEqual(123, (int)body["variables"]["ids"][0]["modId"]);
                       return PageTextResponse(new JObject
                       {
                           ["summary"] = "Cats &amp; dogs",
                           ["description"] = "[b]One[/b]\n<br />\n<br />C:&#92;Mods &lt;folder&gt;<br />End"
                       });
                   })))
            {
                NexusModPageText text = await client.GetModPageTextAsync("subnautica", 123, CancellationToken.None);
                Assert.AreEqual("Cats & dogs", text.ShortDescription);
                Assert.AreEqual("[b]One[/b]\n\nC:\\Mods <folder>\nEnd", text.Description);
            }
        }

        [Test]
        public async Task DoubledLineBreaksAreReadAsSingleLineBreaks()
        {
            using (NexusModsApiClient client = new NexusModsApiClient("test-key",
                       new TestHandler(request => PageTextResponse(new JObject
                       {
                           ["summary"] = "Short text",
                           ["description"] = "One\n\n<br />Two\n\n<br />\n\n<br />Three"
                       }))))
            {
                NexusModPageText text = await client.GetModPageTextAsync("subnautica", 123, CancellationToken.None);
                Assert.AreEqual("One\nTwo\n\nThree", text.Description);
            }
        }

        [Test]
        public async Task MissingModIsReportedWhenGettingPageText()
        {
            using (NexusModsApiClient client = new NexusModsApiClient("test-key",
                       new TestHandler(request => PageTextResponse())))
            {
                try
                {
                    await client.GetModPageTextAsync("subnautica", 123, CancellationToken.None);
                }
                catch (InvalidOperationException exception)
                {
                    StringAssert.Contains("did not find mod 123", exception.Message);
                    return;
                }

                Assert.Fail("Expected a missing mod to be reported.");
            }
        }

        private static HttpResponseMessage PageTextResponse(params JObject[] nodes) =>
            Response(HttpStatusCode.OK, new JObject
            {
                ["data"] = new JObject { ["legacyModsByDomain"] = new JObject { ["nodes"] = new JArray(nodes) } }
            }.ToString());

        // Stops at the upload request that follows the page update
        private async Task<JObject> PublishAndCapturePageUpdate(string shortDescription, string pageDescription)
        {
            int requests = 0;
            JObject body = null;
            using (NexusModsApiClient client = new NexusModsApiClient("test-key", new TestHandler(request =>
                   {
                       if (++requests == 1)
                       {
                           Assert.AreEqual("https://api.nexusmods.com/v3/games/subnauticabelowzero/mods/123",
                               request.RequestUri.AbsoluteUri);
                           return Response(HttpStatusCode.OK, "{\"data\":{\"id\":\"987\"}}");
                       }

                       if (requests == 2)
                       {
                           Assert.AreEqual("PATCH", request.Method.Method);
                           Assert.AreEqual("https://api.nexusmods.com/v3/mods/987", request.RequestUri.AbsoluteUri);
                           body = JObject.Parse(request.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                           return Response(HttpStatusCode.NoContent, "");
                       }

                       StringAssert.EndsWith("/uploads/multipart", request.RequestUri.AbsoluteUri);
                       return Response(HttpStatusCode.Forbidden, "Stop here");
                   })))
            {
                await PublishExpectingFailure(client, shortDescription, pageDescription);
                Assert.AreEqual(3, requests);
            }

            return body;
        }

        private async Task<HttpRequestException> PublishExpectingFailure(
            NexusModsApiClient client,
            string shortDescription,
            string pageDescription)
        {
            NexusModsUploadOptions options = new NexusModsUploadOptions();
            SetField(options, "fileGroupId", "456");
            SetField(options, "gameScopedModId", "123");
            SetField(options, "shortDescription", shortDescription);
            try
            {
                await client.UploadNewVersionAsync(options, archivePath, "1.0.0", null,
                    new Progress<UploadProgress>(), CancellationToken.None, null, pageDescription);
            }
            catch (HttpRequestException exception)
            {
                return exception;
            }

            Assert.Fail("Expected publishing to fail with an HttpRequestException.");
            return null;
        }

        private static void SetField(NexusModsUploadOptions options, string name, string value) =>
            typeof(NexusModsUploadOptions).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(options, value);

        private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
            new HttpResponseMessage(status) { Content = new StringContent(body) };

        private sealed class TestHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> respond;

            public TestHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => this.respond = respond;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
                CancellationToken cancellationToken) => Task.FromResult(respond(request));
        }
    }
}
