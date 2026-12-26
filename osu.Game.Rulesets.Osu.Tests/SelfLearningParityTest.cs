// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Replays.SelfLearning;
using osu.Game.Rulesets.Osu.Tests.Mods;
using osuTK;

namespace osu.Game.Rulesets.Osu.Tests
{
    /// <summary>
    /// Checks this implementation against play recorded from the Python trainer. The fixture is regenerated together
    /// with the weights by the trainer's <c>export</c> command.
    /// </summary>
    [TestFixture]
    public class SelfLearningParityTest
    {
        [Test]
        public void TestMatchesTrainer()
        {
            var fixture = load();
            var simulator = new SelfLearningSimulator(fixture.Map, SelfLearningNetwork.LoadBuiltIn(SelfLearningStage.Master), new Vector2(fixture.Start[0], fixture.Start[1]));
            simulator.Run();

            // the trainer records the end of each 16 ms step; key changes and break skips add frames in between.
            // a key change at the very start of a step shares its time with the end of the previous step, which comes first.
            var byTime = simulator.Frames.GroupBy(f => System.Math.Round(f.Time, 2)).ToDictionary(g => g.Key, g => g.First());

            foreach (double[] expected in fixture.Frames)
            {
                Assert.That(byTime.TryGetValue(System.Math.Round(expected[0], 2), out var actual), $"no frame at {expected[0]}");
                Assert.That(actual.Position.X, Is.EqualTo(expected[1]).Within(0.5), $"x at {expected[0]}");
                Assert.That(actual.Position.Y, Is.EqualTo(expected[2]).Within(0.5), $"y at {expected[0]}");
                Assert.That(actual.Pressed, Is.EqualTo(expected[3] > 0), $"key at {expected[0]}");
            }

            Assert.That(simulator.Hits, Is.EqualTo(fixture.Hits));
            Assert.That(simulator.Misses, Is.EqualTo(fixture.Misses));
        }

        [Test]
        public void TestEveryStageLoads([Values] SelfLearningStage stage)
        {
            var mod = new OsuModSelfLearningAI { Stage = { Value = stage } };
            var beatmap = new OsuRuleset().CreateBeatmapConverter(TestSceneOsuModSelfLearningAI.CreateBeatmap()).Convert();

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

        private static Fixture load()
        {
            using var stream = typeof(SelfLearningParityTest).Assembly.GetManifestResourceStream("osu.Game.Rulesets.Osu.Tests.Resources.SelfLearning.parity.json")!;
            using var reader = new StreamReader(stream);
            return JsonConvert.DeserializeObject<Fixture>(reader.ReadToEnd())!;
        }

        private class Fixture
        {
            public SelfLearningMap Map = new SelfLearningMap();
            public float[] Start = [];
            public List<double[]> Frames = new List<double[]>();
            public int Hits;
            public int Misses;
        }
    }
}
