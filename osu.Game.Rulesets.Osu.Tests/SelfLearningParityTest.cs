// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Beatmaps;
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
        public void TestLongDenseMapUsesLittleMemory()
        {
            var random = new System.Random(1);
            var objects = Enumerable.Range(0, 5000).Select(i => new SelfLearningObject
            {
                Kind = i % 3 == 2 ? SelfLearningObjectKind.Slider : SelfLearningObjectKind.Circle,
                StartTime = i * 70,
                // sliders deliberately overlap the objects after them.
                EndTime = i * 70 + (i % 3 == 2 ? 300 : 0),
                Position = new Vector2(random.Next(512), random.Next(384)),
                Path = new[] { new Vector2(100, 100), new Vector2(400, 300) },
                Spans = 30,
                Checkpoints = i % 3 == 2 ? new double[] { i * 70 + 150, i * 70 + 264 } : [],
            }).ToArray();
            var map = new SelfLearningMap { Objects = objects, Radius = 36, GreatWindow = 20, OkWindow = 60, MehWindow = 100, Preempt = 450, SpinsPerSecond = 3.75 };

            foreach (bool explore in new[] { false, true })
            {
                long before = System.GC.GetTotalMemory(true);
                var simulator = new SelfLearningSimulator(map, SelfLearningNetwork.LoadBuiltIn(SelfLearningStage.Master), explore: explore);
                simulator.Run();
                long used = System.GC.GetTotalMemory(true) - before;

                Assert.That(simulator.Hits + simulator.Misses, Is.EqualTo(objects.Length));
                Assert.That(used, Is.LessThan(20_000_000));
                System.GC.KeepAlive(simulator);
            }
        }

        [Test]
        public void TestCommentatorIsReadableAndDoesNotRepeatItself([Values] SelfLearningStage stage)
        {
            var commentator = new SelfLearningCommentator(stage, 1);
            string? previous = null;
            int comments = 0;

            for (int i = 0; i < 2000; i++)
            {
                if (i % 7 == 0)
                {
                    for (int j = 0; j < i % 90; j++)
                        commentator.OnHit();
                }

                string? comment = commentator.OnMiss((SelfLearningMissKind)(i % 3), i * 1000);
                if (comment == null)
                    continue;

                comments++;
                Assert.That(comment, Does.Not.Contain("{"));
                Assert.That(comment, Is.Not.EqualTo(previous));
                Assert.That(comment.Length, Is.LessThan(80));
                previous = comment;
            }

            Assert.That(comments, Is.InRange(500, 1500));
        }

        [Test]
        public void TestLearningStageUsesTheTrainersFolder()
        {
            string directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            var progress = new SelfLearningProgress(directory);
            var beatmap = new BeatmapInfo { MD5Hash = new string('a', 32), Hash = new string('b', 64) };
            float[] observation = Enumerable.Range(0, SelfLearningSimulator.OBSERVATION_SIZE).Select(i => i % 5 * 0.2f).ToArray();

            float[] evaluate(SelfLearningNetwork network) => network.Evaluate(observation).ToArray();
            float[] novice = evaluate(SelfLearningNetwork.LoadBuiltIn(SelfLearningStage.Novice));
            float[] master = evaluate(SelfLearningNetwork.LoadBuiltIn(SelfLearningStage.Master));

            // without the trainer nothing is written, and Novice is used.
            progress.RecordPlay(beatmap);
            Assert.That(Directory.Exists(directory), Is.False);
            Assert.That(evaluate(progress.LoadNetwork()), Is.EqualTo(novice));

            Directory.CreateDirectory(directory);

            try
            {
                progress.RecordPlay(beatmap);
                progress.RecordPlay(beatmap);
                progress.RecordPlay(new BeatmapInfo());
                string line = $"{beatmap.MD5Hash} {beatmap.Hash}\n";
                Assert.That(File.ReadAllText(Path.Combine(directory, "plays.log")), Is.EqualTo(line + line));

                using (var source = typeof(SelfLearningNetwork).Assembly.GetManifestResourceStream("osu.Game.Rulesets.Osu.Resources.SelfLearning.master.bin")!)
                using (var target = File.Create(Path.Combine(directory, "policy.bin")))
                    source.CopyTo(target);
                Assert.That(evaluate(progress.LoadNetwork()), Is.EqualTo(master));

                // a damaged file must not stop the map from starting.
                File.WriteAllText(Path.Combine(directory, "policy.bin"), "OSAI");
                Assert.That(evaluate(progress.LoadNetwork()), Is.EqualTo(novice));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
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
