// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using System.Numerics;
using System.Text;

namespace osu.Game.Rulesets.Osu.Replays.SelfLearning
{
    /// <summary>
    /// The trained policy: a small fully-connected network evaluated on the CPU.
    /// Weights (16-bit floats) are produced by the trainer's <c>export</c> command.
    /// </summary>
    public class SelfLearningNetwork
    {
        /// <summary>
        /// When a file of this name exists next to the game executable it is used instead of the built-in <see cref="SelfLearningStage.Master"/> weights,
        /// so that a newly trained policy can be tried without rebuilding.
        /// </summary>
        public const string OVERRIDE_FILENAME = "self-learning-policy.bin";

        private const string resource_prefix = "osu.Game.Rulesets.Osu.Resources.SelfLearning.";
        private const string magic = "OSAI";
        private const int version = 2;
        private const float layer_norm_epsilon = 1e-5f;

        public readonly int Inputs;
        public readonly int Outputs;

        private readonly int width;
        private readonly Layer first;
        private readonly Layer second;
        private readonly Layer output;

        private readonly float[] hidden1;
        private readonly float[] hidden2;
        private readonly float[] result;

        public SelfLearningNetwork(Stream stream)
        {
            using var reader = new BinaryReader(stream, Encoding.ASCII, true);

            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != magic || reader.ReadInt32() != version)
                throw new InvalidDataException("Not a compatible self-learning policy file.");

            Inputs = reader.ReadInt32();
            width = reader.ReadInt32();
            Outputs = reader.ReadInt32();

            if (Inputs != SelfLearningSimulator.OBSERVATION_SIZE || Outputs != SelfLearningSimulator.ACTION_SIZE || width < 1 || width > 4096)
                throw new InvalidDataException("The self-learning policy file has an unexpected shape.");

            first = new Layer(reader, Inputs, width, true);
            second = new Layer(reader, width, width, true);
            output = new Layer(reader, width, Outputs, false);

            hidden1 = new float[width];
            hidden2 = new float[width];
            result = new float[Outputs];
        }

        public static SelfLearningNetwork Load(SelfLearningStage stage)
        {
            if (stage == SelfLearningStage.Learning)
                return new SelfLearningProgress().LoadNetwork();

            string path = Path.Combine(AppContext.BaseDirectory, OVERRIDE_FILENAME);

            if (stage == SelfLearningStage.Master && File.Exists(path))
            {
                using var file = File.OpenRead(path);
                return new SelfLearningNetwork(file);
            }

            return LoadBuiltIn(stage);
        }

        public static SelfLearningNetwork LoadBuiltIn(SelfLearningStage stage)
        {
            string name = $"{resource_prefix}{stage.ToString().ToLowerInvariant()}.bin";

            using var stream = typeof(SelfLearningNetwork).Assembly.GetManifestResourceStream(name)
                               ?? throw new FileNotFoundException("The built-in self-learning policy is missing.", name);
            return new SelfLearningNetwork(stream);
        }

        /// <summary>
        /// Evaluates the policy. The returned array is reused by the next call.
        /// </summary>
        public float[] Evaluate(float[] observation)
        {
            first.Apply(observation, hidden1);
            second.Apply(hidden1, hidden2);
            output.Apply(hidden2, result);
            return result;
        }

        private class Layer
        {
            private readonly int inputs;
            private readonly float[] weights;
            private readonly float[] bias;
            private readonly float[]? normScale;
            private readonly float[]? normBias;

            public Layer(BinaryReader reader, int inputs, int outputs, bool hidden)
            {
                this.inputs = inputs;
                weights = read(reader, inputs * outputs);
                bias = read(reader, outputs);

                if (hidden)
                {
                    normScale = read(reader, outputs);
                    normBias = read(reader, outputs);
                }
            }

            public void Apply(float[] source, float[] target)
            {
                for (int i = 0; i < target.Length; i++)
                    target[i] = dot(weights, i * inputs, source, inputs) + bias[i];

                if (normScale == null || normBias == null)
                    return;

                // layer normalisation followed by SiLU.
                double mean = 0, variance = 0;
                foreach (float v in target)
                    mean += v;
                mean /= target.Length;
                foreach (float v in target)
                    variance += (v - mean) * (v - mean);
                variance /= target.Length;
                float scale = (float)(1 / Math.Sqrt(variance + layer_norm_epsilon));

                for (int i = 0; i < target.Length; i++)
                {
                    float v = (target[i] - (float)mean) * scale * normScale[i] + normBias[i];
                    target[i] = v / (1 + MathF.Exp(-v));
                }
            }

            private static float dot(float[] a, int offset, float[] b, int length)
            {
                var sum = Vector<float>.Zero;
                int i = 0;

                for (; i <= length - Vector<float>.Count; i += Vector<float>.Count)
                    sum += new Vector<float>(a, offset + i) * new Vector<float>(b, i);

                float total = Vector.Sum(sum);
                for (; i < length; i++)
                    total += a[offset + i] * b[i];
                return total;
            }

            private static float[] read(BinaryReader reader, int count)
            {
                float[] values = new float[count];
                for (int i = 0; i < count; i++)
                    values[i] = (float)reader.ReadHalf();
                return values;
            }
        }
    }
}
