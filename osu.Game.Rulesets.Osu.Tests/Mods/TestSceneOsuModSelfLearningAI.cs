// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Replays.SelfLearning;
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
        public void TestEveryStageLoads([Values] SelfLearningStage stage)
        {
            var mod = new OsuModSelfLearningAI { Stage = { Value = stage } };
            var beatmap = new OsuRuleset().CreateBeatmapConverter(createBeatmap()).Convert();

            foreach (var h in beatmap.HitObjects)
                h.ApplyDefaults(beatmap.ControlPointInfo, beatmap.Difficulty);

            Assert.That(mod.CreateReplayData(beatmap, new Mod[] { mod }).Replay.Frames, Has.Count.GreaterThan(100));
        }

        [Test]
        public void TestIsNeverTreatedAsUserPlay()
        {
            var mod = new OsuModSelfLearningAI();
            Assert.That(mod.UserPlayable, Is.False);
            Assert.That(mod.Ranked, Is.False);
            Assert.That(mod.ValidForMultiplayer, Is.False);
            // the autoplay shortcut must keep starting the regular autoplay.
            Assert.That(new OsuRuleset().GetAutoplayMod(), Is.TypeOf<OsuModAutoplay>());
        }

        private void runTest(params Mod[] extraMods) => CreateModTest(new ModTestData
        {
            Autoplay = false,
            Mods = extraMods.Append(new OsuModSelfLearningAI()).ToArray(),
            CreateBeatmap = createBeatmap,
            // judged by actual gameplay, not by the policy's own simulation.
            PassCondition = () => Player.ScoreProcessor.HasCompleted.Value
                                  && Player.ScoreProcessor.Accuracy.Value > 0.9
        });

        private static IBeatmap createBeatmap()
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

            return new Beatmap
            {
                HitObjects = objects,
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                Difficulty = { CircleSize = 4, OverallDifficulty = 7, ApproachRate = 8 }
            };
        }
    }
}
