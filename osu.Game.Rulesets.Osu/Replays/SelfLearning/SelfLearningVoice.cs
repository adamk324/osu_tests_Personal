// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace osu.Game.Rulesets.Osu.Replays.SelfLearning
{
    /// <summary>
    /// Asks a language model running on this computer (llama.cpp's <c>llama-server</c>) to comment on a miss.
    /// Nothing is ever sent to another machine.
    /// </summary>
    public class SelfLearningVoice
    {
        public const int PORT = 8732;

        private const int max_length = 95;
        private const int remembered_lines = 6;

        private static readonly TimeSpan probe_timeout = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan reply_timeout = TimeSpan.FromSeconds(2.5);

        // proxies are bypassed so that requests cannot leave this computer.
        private static readonly HttpClient client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

        private readonly string baseUrl;
        private readonly string personality;
        private readonly Queue<string> recent = new Queue<string>();

        public SelfLearningVoice(SelfLearningStage stage, string map, int port = PORT)
        {
            baseUrl = $"http://127.0.0.1:{port}";
            personality = "You are an AI playing the rhythm game osu! live, in front of a viewer. You just missed. "
                          + $"{describe(stage)} The map is \"{map}\". "
                          + "Reply with ONE short, funny, spontaneous reaction of at most 12 words, spoken in first person. "
                          + "Be a sore loser: roast yourself, the map, the mapper or the viewer's setup. Be unpredictable and specific. "
                          + "Swear freely (fuck, shit, damn, bullshit are all fine). No slurs. "
                          + "Plain text only: no quotation marks, no emoji, no hashtags, no explanation.";
        }

        private static string describe(SelfLearningStage stage)
        {
            switch (stage)
            {
                case SelfLearningStage.Untrained:
                    return "You have never been trained, have no idea what this game is and flail randomly.";

                case SelfLearningStage.Beginner:
                case SelfLearningStage.Novice:
                    return "You have only trained for a few minutes and are bad, but overconfident.";

                case SelfLearningStage.Master:
                    return "You trained for 300 million steps, almost never miss and are insufferably arrogant about it.";

                default:
                    return "You are decent at this and take every miss personally.";
            }
        }

        /// <summary>
        /// Whether a model is running and ready to answer.
        /// </summary>
        public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(probe_timeout);
                using var response = await client.GetAsync($"{baseUrl}/health", timeout.Token).ConfigureAwait(false);
                return response.IsSuccessStatusCode;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
            {
                return false;
            }
        }

        /// <returns>A comment, or <c>null</c> if the model failed or took too long.</returns>
        public async Task<string?> CommentAsync(string situation, CancellationToken cancellationToken)
        {
            string prompt = situation;

            lock (recent)
            {
                if (recent.Count > 0)
                    prompt += " Do not reuse the jokes or openings you already made: " + string.Join(" / ", recent);
            }

            string body = JsonConvert.SerializeObject(new
            {
                messages = new[]
                {
                    new { role = "system", content = personality },
                    new { role = "user", content = prompt }
                },
                max_tokens = 40,
                temperature = 1.0,
                top_p = 0.95,
                // answer straight away instead of reasoning first.
                chat_template_kwargs = new { enable_thinking = false }
            });

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(reply_timeout);
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await client.PostAsync($"{baseUrl}/v1/chat/completions", content, timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                string? comment = clean(JObject.Parse(json).SelectToken("choices[0].message.content")?.ToString());

                if (comment != null)
                {
                    lock (recent)
                    {
                        recent.Enqueue(comment);
                        if (recent.Count > remembered_lines)
                            recent.Dequeue();
                    }
                }

                return comment;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Reduces a reply to one displayable line.
        /// </summary>
        private static string? clean(string? reply)
        {
            int thinking = reply?.LastIndexOf("</think>", StringComparison.Ordinal) ?? -1;
            if (thinking >= 0)
                reply = reply!.Substring(thinking + "</think>".Length);

            string? line = reply?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
            if (line == null || line.StartsWith('<'))
                return null;

            // the game's font has no emoji.
            line = new string(line.Where(c => !char.IsSurrogate(c) && !char.IsControl(c) && c != '*' && c != '\uFE0F').ToArray()).Trim().Trim('"', '\u201C', '\u201D').Trim();

            if (line.Length > max_length)
            {
                int end = line.LastIndexOf(' ', max_length - 3);
                line = line.Substring(0, end > 0 ? end : max_length - 3) + "...";
            }

            return line.Length > 0 ? line : null;
        }
    }
}
