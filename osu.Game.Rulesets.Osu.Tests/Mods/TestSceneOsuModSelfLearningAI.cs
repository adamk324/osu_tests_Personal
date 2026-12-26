// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Logging;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Replays.SelfLearning;
using osu.Game.Rulesets.Osu.UI;
using osuTK;

namespace osu.Game.Rulesets.Osu.Tests.Mods
{
    public partial class TestSceneOsuModSelfLearningAI : OsuModTestScene
    {
        [Test]
        public void TestPlaysCirclesSlidersAndSpinner() => runTest();

        [Test]
        public void TestDoubleTime() => runTest(new OsuModDoubleTime());

        [Test]
        public void TestHardRock() => runTest(new OsuModHardRock());

        [Test]
        public void TestUntrainedCommentsOnMisses() => CreateModTest(new ModTestData
        {
            Autoplay = false,
            Mod = new OsuModSelfLearningAI { Stage = { Value = SelfLearningStage.Untrained } },
            CreateBeatmap = CreateBeatmap,
            PassCondition = () => Player.ChildrenOfType<SelfLearningCommentDisplay>().SingleOrDefault()?.CurrentComment.Length > 0
        });

        [Test]
        public void TestCommentsCanBeDisabled() => CreateModTest(new ModTestData
        {
            Autoplay = false,
            Mod = new OsuModSelfLearningAI { Stage = { Value = SelfLearningStage.Untrained }, Comments = { Value = false } },
            CreateBeatmap = CreateBeatmap,
            PassCondition = () => Player.Results.Any(r => !r.IsHit) && !Player.ChildrenOfType<SelfLearningCommentDisplay>().Any()
        });

        private void runTest(params Mod[] extraMods) => CreateModTest(new ModTestData
        {
            Autoplay = false,
            Mods = extraMods.Append(new OsuModSelfLearningAI()).ToArray(),
            CreateBeatmap = CreateBeatmap,
            // judged by actual gameplay, not by the policy's own simulation.
            PassCondition = () =>
            {
                if (!Player.ScoreProcessor.HasCompleted.Value)
                    return false;

                var score = Player.ScoreProcessor;
                Logger.Log($"AI result: {score.Accuracy.Value:P2}, {string.Join(", ", score.Statistics.Select(s => $"{s.Key} {s.Value}"))}", level: LogLevel.Important);
                // one mistake is allowed, but the spinner has to be cleared.
                return score.Accuracy.Value > 0.9 && Player.Results.Any(r => r.HitObject is Spinner && r.IsHit);
            }
        });

        internal static IBeatmap CreateBeatmap()
        {
            var objects = new List<HitObject>();
            var random = new Random(1);

            for (int i = 0; i < 24; i++)
            {
                double time = 1500 + i * 400;
                var position = new Vector2(80 + random.Next(300), 60 + random.Next(260));

                if (i % 4 == 3)
                {
                    objects.Add(new Slider
                    {
                        StartTime = time,
                        Position = position,
                        Path = new SliderPath(new[] { new PathControlPoint(), new PathControlPoint(new Vector2(position.X > 230 ? -100 : 100, 0)) })
                    });
                }
                else
                    objects.Add(new HitCircle { StartTime = time, Position = position });
            }

            objects.Add(new Spinner { StartTime = 12000, Duration = 2000, Position = new Vector2(256, 192) });

            // 150 BPM, so that sliders end before the next object starts.
            var controlPoints = new ControlPointInfo();
            controlPoints.Add(0, new TimingControlPoint { BeatLength = 400 });

            return new Beatmap
            {
                ControlPointInfo = controlPoints,
                HitObjects = objects,
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                Difficulty = { CircleSize = 4, OverallDifficulty = 7, ApproachRate = 8 }
            };
        }
    }
}
