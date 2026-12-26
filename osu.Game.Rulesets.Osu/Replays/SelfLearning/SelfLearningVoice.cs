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
        private const int remembered_lines = 4;
        private const int examples_shown = 5;

        private static readonly TimeSpan probe_timeout = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan reply_timeout = TimeSpan.FromSeconds(2.5);

        // proxies are bypassed so that requests cannot leave this computer.
        private static readonly HttpClient client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

        private readonly string baseUrl;
        private readonly string personality;
        private readonly string[] stageExamples;
        private readonly Queue<(string situation, string comment)> recent = new Queue<(string situation, string comment)>();

        public SelfLearningVoice(SelfLearningStage stage, string map, int port = PORT)
        {
            baseUrl = $"http://127.0.0.1:{port}";
            personality = "You are the voice of an AI bot playing the rhythm game osu! while a viewer watches. "
                          + "You are software: no hands, thumbs, eyes or ears, just a cursor and a neural network. "
                          + "Each time you miss, blurt out one short, funny line, at most 12 words, that makes sense for what just happened. "
                          + "Dry, petty and sweary: blame the map, the mapper, the song, the circles, the viewer or your own training. Vary who you blame. "
                          + "No slurs. Plain text, no quotation marks, no emoji. "
                          + $"{describe(stage)} The map is \"{map}\".";
            stageExamples = examplesFor(stage);
        }

        // a small model picks up the tone far better from examples than from instructions.
        private static readonly (string situation, string comment)[] examples =
        {
            ("You missed a circle. Total misses so far: 3.", "I hit that. The game is lying."),
            ("You failed a spinner. Total misses so far: 2.", "I'm a neural net, not a fucking washing machine."),
            ("You missed a circle. It destroyed your 230 combo. Total misses so far: 1.", "230 combo down the shitter. I'd like to speak to the mapper."),
            ("You dropped a slider. Total misses so far: 8.", "I let go early. Commitment issues."),
            ("You missed a circle. That is 7 misses in a row. Total misses so far: 40.", "7 in a row. At least I'm fucking consistent."),
            ("You missed a circle. Total misses so far: 12.", "That was lag. I run locally, but it was lag."),
            ("You missed a circle. Total misses so far: 5.", "Somewhere, a loss function is crying."),
            ("You dropped a slider. Total misses so far: 3.", "Follow the ball, they said. Fuck the ball."),
        };

        private static string[] examplesFor(SelfLearningStage stage)
        {
            switch (stage)
            {
                case SelfLearningStage.Untrained:
                    return ["What the fuck is a circle?", "Am I winning?", "What does clicking do?"];

                case SelfLearningStage.Beginner:
                case SelfLearningStage.Novice:
                case SelfLearningStage.Learning:
                    return ["I peaked at the tutorial.", "I'm learning, damn it!"];

                case SelfLearningStage.Master:
                    return ["That wasn't a miss, it was a stylistic choice.", "I don't miss. Check the fucking replay."];

                default:
                    return ["Ass. Complete ass.", "Autoplay would've hit that, the smug bastard."];
            }
        }

        private static string describe(SelfLearningStage stage)
        {
            switch (stage)
            {
                case SelfLearningStage.Untrained:
                    return "You have never been trained. You do not know what this game, a circle or clicking is.";

                case SelfLearningStage.Beginner:
                case SelfLearningStage.Novice:
                    return "You have trained for two minutes. You are terrible and overconfident.";

                case SelfLearningStage.Learning:
                    return "You are learning from every single play and insist that you are getting better, whatever the evidence.";

                case SelfLearningStage.Master:
                    return "You trained for 300 million steps, almost never miss, and are insufferably arrogant.";

                default:
                    return "You are decent and take every miss personally.";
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
            catch (Exception)
            {
                return false;
            }
        }

        /// <returns>A comment, or <c>null</c> if the model failed or took too long.</returns>
        public async Task<string?> CommentAsync(string situation, CancellationToken cancellationToken)
        {
            var random = Random.Shared;

            var shown = examples.OrderBy(_ => random.Next()).Take(examples_shown)
                                .Concat(stageExamples.Select(c => (situation: $"You missed a circle. Total misses so far: {random.Next(2, 20)}.", comment: c)))
                                .OrderBy(_ => random.Next())
                                .ToList();

            // earlier comments of this play follow the examples, so that the model does not repeat itself.
            lock (recent)
                shown.AddRange(recent);

            var messages = new List<object> { new { role = "system", content = personality } };

            foreach (var (exampleSituation, comment) in shown)
            {
                messages.Add(new { role = "user", content = exampleSituation });
                messages.Add(new { role = "assistant", content = comment });
            }

            messages.Add(new { role = "user", content = situation });

            string body = JsonConvert.SerializeObject(new
            {
                messages,
                max_tokens = 40,
                temperature = 1.0,
                top_p = 0.95,
                min_p = 0.05,
                presence_penalty = 0.6,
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
                        recent.Enqueue((situation, comment));
                        if (recent.Count > remembered_lines)
                            recent.Dequeue();
                    }
                }

                return comment;
            }
            catch (Exception)
            {
                // the model may be closed at any moment. a missing joke must never disturb gameplay.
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
