// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osuTK;

namespace osu.Game.Rulesets.Osu.Replays.SelfLearning
{
    public enum SelfLearningObjectKind
    {
        Circle,
        Slider,
        Spinner
    }

    /// <summary>
    /// A hit object as the policy sees it. All times are in real (rate-adjusted) milliseconds.
    /// </summary>
    public class SelfLearningObject
    {
        public SelfLearningObjectKind Kind;
        public double StartTime;
        public double EndTime;
        public Vector2 Position;
        public double BeatLength = 500;

        /// <summary>The number of times a slider's path is travelled.</summary>
        public int Spans = 1;

        /// <summary>Evenly spaced points along one span of a slider.</summary>
        public Vector2[] Path = [];

        /// <summary>Times of slider ticks, repeats and the (leniently early) tail.</summary>
        public double[] Checkpoints = [];
    }

    public class SelfLearningMap
    {
        public SelfLearningObject[] Objects = [];
        public double Radius;
        public double GreatWindow;
        public double OkWindow;
        public double MehWindow;
        public double Preempt;
        public double SpinsPerSecond;
    }
}
