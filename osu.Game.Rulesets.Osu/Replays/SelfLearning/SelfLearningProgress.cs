// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using osu.Framework.Logging;
using osu.Game.Beatmaps;

namespace osu.Game.Rulesets.Osu.Replays.SelfLearning
{
    /// <summary>
    /// The link between the <see cref="SelfLearningStage.Learning"/> stage and the trainer, which runs outside the game.
    /// The game notes which maps were played, and the trainer hands back an improved policy.
    /// </summary>
    public class SelfLearningProgress
    {
        private readonly string directory;

        /// <param name="directory">The shared folder. Created by the trainer (<c>learning.py</c>), never by the game.</param>
        public SelfLearningProgress(string? directory = null)
        {
            this.directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".osu-self-learning");
        }

        /// <summary>
        /// Loads the newest policy, or the <see cref="SelfLearningStage.Novice"/> it starts from if there is none.
        /// </summary>
        public SelfLearningNetwork LoadNetwork()
        {
            try
            {
                string path = Path.Combine(directory, "policy.bin");

                if (File.Exists(path))
                {
                    // read at once, to keep the file free for the trainer to replace.
                    using var stream = new MemoryStream(File.ReadAllBytes(path));
                    return new SelfLearningNetwork(stream);
                }
            }
            catch (Exception e)
            {
                // also covers a damaged or outdated file.
                Logger.Log($"Could not load the learning AI, using Novice instead: {e.Message}", level: LogLevel.Important);
            }

            return SelfLearningNetwork.LoadBuiltIn(SelfLearningStage.Novice);
        }

        /// <summary>
        /// Notes a play for the trainer. Does nothing if the trainer has never been used.
        /// </summary>
        public void RecordPlay(IBeatmapInfo beatmap)
        {
            if (!Directory.Exists(directory) || beatmap.MD5Hash.Length != 32 || beatmap.Hash.Length != 64)
                return;

            try
            {
                File.AppendAllText(Path.Combine(directory, "plays.log"), $"{beatmap.MD5Hash} {beatmap.Hash}\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Logger.Log($"Could not note this play for the learning AI: {e.Message}");
            }
        }
    }
}
