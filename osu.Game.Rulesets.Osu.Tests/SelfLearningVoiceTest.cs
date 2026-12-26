// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Rulesets.Osu.Replays.SelfLearning;

namespace osu.Game.Rulesets.Osu.Tests
{
    [TestFixture]
    public class SelfLearningVoiceTest
    {
        [TestCase("\"Fuck that circle.\" \U0001F624\n\nExplanation: ...", "Fuck that circle.")]
        [TestCase("<think>\nhm\n</think>\n\nWell, shit.", "Well, shit.")]
        public async Task TestCleansReply(string reply, string expected)
        {
            using var server = new FakeServer(18732, reply);
            var voice = new SelfLearningVoice(SelfLearningStage.Master, "Artist - \"Title\"", 18732);

            Assert.That(await voice.IsAvailableAsync(CancellationToken.None), Is.True);
            Assert.That(await voice.CommentAsync("You missed a circle.", CancellationToken.None), Is.EqualTo(expected));
            Assert.That(server.LastBody, Does.Contain("You missed a circle."));
        }

        [Test]
        public async Task TestLongReplyIsShortened()
        {
            using var server = new FakeServer(18733, new string('a', 60) + " " + new string('b', 60));
            string? comment = await new SelfLearningVoice(SelfLearningStage.Novice, "map", 18733).CommentAsync("miss", CancellationToken.None);
            Assert.That(comment, Is.EqualTo(new string('a', 60) + "..."));
        }

        [Test]
        public async Task TestNoModelRunning()
        {
            var voice = new SelfLearningVoice(SelfLearningStage.Master, "map", 18734);
            Assert.That(await voice.IsAvailableAsync(CancellationToken.None), Is.False);
            Assert.That(await voice.CommentAsync("miss", CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task TestBrokenReplyIsIgnored()
        {
            using var server = new FakeServer(18736, FakeServer.BROKEN_REPLY);
            Assert.That(await new SelfLearningVoice(SelfLearningStage.Master, "map", 18736).CommentAsync("miss", CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task TestSlowModelIsGivenUpOn()
        {
            using var server = new FakeServer(18735, "too late", 6000);
            Assert.That(await new SelfLearningVoice(SelfLearningStage.Master, "map", 18735).CommentAsync("miss", CancellationToken.None), Is.Null);
        }

        internal class FakeServer : System.IDisposable
        {
            public const string BROKEN_REPLY = "\0";

            public string LastBody = string.Empty;

            private readonly HttpListener listener = new HttpListener();

            public FakeServer(int port, string reply, int delay = 0)
            {
                listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                listener.Start();
                Task.Run(async () =>
                {
                    try
                    {
                        while (listener.IsListening)
                            await answer(reply, delay).ConfigureAwait(false);
                    }
                    catch (System.Exception)
                    {
                        // closing the listener aborts whatever it was waiting for.
                    }
                });
            }

            private async Task answer(string reply, int delay)
            {
                var context = await listener.GetContextAsync().ConfigureAwait(false);

                using (var reader = new StreamReader(context.Request.InputStream))
                    LastBody = await reader.ReadToEndAsync().ConfigureAwait(false);

                await Task.Delay(delay).ConfigureAwait(false);

                byte[] data = reply == BROKEN_REPLY
                    ? Encoding.UTF8.GetBytes("not json")
                    : Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new { choices = new[] { new { message = new { content = reply } } } }));
                await context.Response.OutputStream.WriteAsync(data).ConfigureAwait(false);
                context.Response.Close();
            }

            public void Dispose() => listener.Close();
        }
    }
}
