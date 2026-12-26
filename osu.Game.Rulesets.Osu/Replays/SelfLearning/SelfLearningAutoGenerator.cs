// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Replays;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Scoring;
using osu.Game.Rulesets.Scoring;
using osuTK;

namespace osu.Game.Rulesets.Osu.Replays.SelfLearning
{
    /// <summary>
    /// Generates a replay by letting the trained policy play the beatmap.
    /// </summary>
    public class SelfLearningAutoGenerator : OsuAutoGeneratorBase
    {
        private const double tail_leniency = 36;

        private readonly SelfLearningNetwork network;
        private readonly bool explore;

        public SelfLearningAutoGenerator(IBeatmap beatmap, IReadOnlyList<Mod> mods, SelfLearningNetwork network, bool explore = false)
            : base(beatmap, mods)
        {
            this.network = network;
            this.explore = explore;
        }

        public override Replay Generate()
        {
            if (Beatmap.HitObjects.Count == 0)
                return Replay;

            // mods with a changing rate are marked incompatible, so one value holds for the whole map.
            double rate = ApplyModsToRate(Beatmap.HitObjects[0].StartTime, 1);

            var simulator = new SelfLearningSimulator(createMap(rate), network, explore: explore);
            simulator.Run();

            // the policy uses a single key. alternate the displayed button on each press.
            bool wasPressed = false;
            var button = OsuAction.RightButton;

            foreach (var frame in simulator.Frames)
            {
                if (frame.Pressed && !wasPressed)
                    button = button == OsuAction.LeftButton ? OsuAction.RightButton : OsuAction.LeftButton;
                wasPressed = frame.Pressed;

                Frames.Add(frame.Pressed
                    ? new OsuReplayFrame(frame.Time * rate, frame.Position, button)
                    : new OsuReplayFrame(frame.Time * rate, frame.Position));
            }

            return Replay;
        }

        private SelfLearningMap createMap(double rate)
        {
            var hitObjects = Beatmap.HitObjects.OfType<OsuHitObject>().OrderBy(h => h.StartTime).ToList();
            double od = Beatmap.Difficulty.OverallDifficulty;

            var windows = new OsuHitWindows();
            windows.SetDifficulty(od);

            return new SelfLearningMap
            {
                Objects = hitObjects.Select(h => createObject(h, rate)).ToArray(),
                Radius = hitObjects[0].Radius,
                GreatWindow = windows.WindowFor(HitResult.Great) / rate,
                OkWindow = windows.WindowFor(HitResult.Ok) / rate,
                MehWindow = windows.WindowFor(HitResult.Meh) / rate,
                Preempt = hitObjects[0].TimePreempt / rate,
                SpinsPerSecond = IBeatmapDifficultyInfo.DifficultyRange(od, Spinner.CLEAR_RPM_RANGE) / 60 * rate,
            };
        }

        private SelfLearningObject createObject(OsuHitObject hitObject, double rate)
        {
            var result = new SelfLearningObject
            {
                StartTime = hitObject.StartTime / rate,
                EndTime = hitObject.GetEndTime() / rate,
                Position = hitObject.StackedPosition,
                BeatLength = Beatmap.ControlPointInfo.TimingPointAt(hitObject.StartTime).BeatLength / rate,
            };

            switch (hitObject)
            {
                case Slider slider:
                    result.Kind = SelfLearningObjectKind.Slider;
                    result.Spans = slider.SpanCount();

                    int points = Math.Clamp((int)Math.Ceiling(slider.Path.Distance / 6) + 1, 2, 300);
                    result.Path = Enumerable.Range(0, points)
                                            .Select(i => slider.StackedPosition + slider.Path.PositionAt(i / (double)(points - 1)))
                                            .ToArray();

                    double tail = Math.Max(slider.StartTime + slider.Duration / 2, slider.EndTime - tail_leniency);
                    result.Checkpoints = slider.NestedHitObjects.Where(n => n is SliderTick || n is SliderRepeat)
                                               .Select(n => n.StartTime)
                                               .Append(tail)
                                               .Order()
                                               .Select(t => t / rate)
                                               .ToArray();
                    break;

                case Spinner:
                    result.Kind = SelfLearningObjectKind.Spinner;
                    result.Position = SPINNER_CENTRE;
                    break;
            }

            return result;
        }
    }
}
