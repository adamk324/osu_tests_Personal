// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

namespace osu.Game.Rulesets.Osu.Replays.SelfLearning
{
    /// <summary>
    /// Snapshots of the policy from different points in its training, from least to most practised.
    /// </summary>
    public enum SelfLearningStage
    {
        /// <summary>
        /// Never trained. Acts at random, exactly as the policy does on its very first training attempt.
        /// </summary>
        Untrained,

        Beginner,
        Novice,
        Intermediate,
        Advanced,
        Master,

        /// <summary>
        /// Starts as <see cref="Novice"/> and improves the more it is played, while the trainer is in use.
        /// </summary>
        Learning
    }
}
