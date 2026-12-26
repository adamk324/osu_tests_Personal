// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using osuTK;

namespace osu.Game.Rulesets.Osu.Replays.SelfLearning
{
    /// <summary>
    /// Lets the policy play a map. This tracks the state the policy was trained to observe (which objects are done, slider
    /// tracking, recent results) and mirrors <c>sim.py</c> and <c>env.py</c> of the trainer; the two must be changed together.
    /// </summary>
    /// <remarks>
    /// Judgements made here only inform the policy. The real result is always decided by gameplay.
    /// </remarks>
    public class SelfLearningSimulator
    {
        public const int OBSERVATION_SIZE = global_features + body_features + objects_ahead * object_features;
        public const int ACTION_SIZE = 4;

        private const int global_features = 23;
        private const int body_features = 14;
        private const int object_features = 21;
        private const int objects_ahead = 5;

        private const double step_length = 16;
        private const double max_speed = 6;
        private const double inertia = 0.3;
        private const double early_limit = 400;
        private const double follow_scale = 2.4;
        private const double max_spin = 0.05;
        private const double centre_x = 256;
        private const double centre_y = 192;

        public readonly record struct Frame(double Time, Vector2 Position, bool Pressed);

        /// <summary>The policy's own view of how many objects it hit and missed.</summary>
        public int Hits { get; private set; }

        public int Misses { get; private set; }

        public readonly List<Frame> Frames = new List<Frame>();

        private readonly SelfLearningMap map;
        private readonly SelfLearningObject[] objects;
        private readonly SelfLearningNetwork network;
        // how widely an untrained policy explores (the trainer's initial standard deviations)
        private static readonly double[] exploration = { Math.Exp(-1), Math.Exp(-1), Math.Exp(-0.5) };

        private readonly Random? explorationRandom;
        private readonly float[] observation = new float[OBSERVATION_SIZE];

        // cursor and key
        private double time, x, y, vx, vy, previousVx, previousVy, pressTime;
        private bool held;

        // progress
        private int current;
        private int body = -1;
        private int checkpoint, checkpointsHit, combo, strayClicks;
        private bool headHit, tracking;
        private double spin, netRotation, lastError, result0, result1, result2;

        public SelfLearningSimulator(SelfLearningMap map, SelfLearningNetwork network, Vector2? startPosition = null, bool explore = false)
        {
            this.map = map;
            this.network = network;
            objects = map.Objects;
            explorationRandom = explore ? new Random(1) : null;

            x = startPosition?.X ?? centre_x;
            y = startPosition?.Y ?? centre_y;

            if (objects.Length > 0)
                time = objects[0].StartTime - map.Preempt - 100;
            pressTime = time - 1000;
        }

        private bool finished => current >= objects.Length && body < 0;

        public void Run()
        {
            if (objects.Length == 0)
                return;

            addFrame();

            // the simulation always ends with the last object; the limit only guards against malformed objects.
            double limit = 5000;
            foreach (var o in objects)
                limit = Math.Max(limit, Math.Max(o.StartTime, o.EndTime) + 5000);

            while (!finished && time < limit)
            {
                observe();
                float[] action = network.Evaluate(observation);
                if (explorationRandom != null)
                    addExploration(action, explorationRandom);
                step(action);
            }

            held = false;
            time += step_length;
            addFrame();
        }

        /// <summary>
        /// Samples an action the way the trainer does, instead of using the most likely one.
        /// </summary>
        private static void addExploration(float[] action, Random random)
        {
            for (int i = 0; i < exploration.Length; i++)
            {
                double normal = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                action[i] += (float)(normal * exploration[i]);
            }

            action[3] = random.NextDouble() < 1 / (1 + Math.Exp(-action[3])) ? 1 : -1;
        }

        private void addFrame() => Frames.Add(new Frame(time, new Vector2((float)x, (float)y), held));

        private static double clamp(double value, double limit) => Math.Min(Math.Max(value, -limit), limit);

        #region Acting

        private void step(float[] action)
        {
            double ax = clamp(action[0], 1), ay = clamp(action[1], 1);
            double gain = max_speed * (0.1 + 0.9 * Math.Min(length(ax, ay), 1));
            double newVx = inertia * vx + (1 - inertia) * ax * gain;
            double newVy = inertia * vy + (1 - inertia) * ay * gain;
            double newX = Math.Min(Math.Max(x + newVx * step_length, -30), 542);
            double newY = Math.Min(Math.Max(y + newVy * step_length, -30), 414);

            previousVx = vx;
            previousVy = vy;
            vx = (newX - x) / step_length;
            vy = (newY - y) / step_length;

            double keyTime = time + (0.5 + 0.5 * clamp(action[2], 1)) * step_length;
            bool press = action[3] > 0;

            strayClicks = 0;
            advance(time + step_length, newX, newY, press, keyTime);

            // nothing is visible during breaks, so wait in place.
            if (!finished && body < 0)
            {
                double idleUntil = objects[current].StartTime - map.Preempt;

                if (idleUntil > time + 50)
                {
                    time = idleUntil;
                    addFrame();
                }
            }
        }

        private void advance(double endTime, double endX, double endY, bool press, double keyTime)
        {
            double startTime = time, startX = x, startY = y;
            keyTime = Math.Min(Math.Max(keyTime, startTime), endTime);
            double u = (keyTime - startTime) / Math.Max(endTime - startTime, 1e-9);
            double keyX = startX + (endX - startX) * u, keyY = startY + (endY - startY) * u;

            if (keyTime > startTime)
                run(startTime, keyTime, startX, startY, keyX, keyY);

            bool changed = press != held;
            held = press;

            if (changed)
            {
                time = keyTime;
                x = keyX;
                y = keyY;
                addFrame();

                if (press)
                {
                    pressTime = keyTime;
                    click(keyTime, keyX, keyY);
                }
            }

            if (endTime > keyTime)
                run(keyTime, endTime, keyX, keyY, endX, endY);

            time = endTime;
            x = endX;
            y = endY;
            addFrame();
        }

        #endregion

        #region Rules

        private static double length(double a, double b) => Math.Sqrt(a * a + b * b);

        private static (double x, double y) ballPosition(SelfLearningObject o, double t)
        {
            double u = Math.Min(Math.Max((t - o.StartTime) / Math.Max(o.EndTime - o.StartTime, 1e-6), 0), 1) * o.Spans;
            int span = Math.Min((int)u, o.Spans - 1);
            u -= span;
            if (span % 2 == 1)
                u = 1 - u;
            u *= o.Path.Length - 1;
            int i = Math.Min((int)u, o.Path.Length - 2);
            double f = u - i;
            Vector2 a = o.Path[i], b = o.Path[i + 1];
            return (a.X * (1 - f) + b.X * f, a.Y * (1 - f) + b.Y * f);
        }

        private static (double x, double y) endPosition(SelfLearningObject o)
            => o.Kind == SelfLearningObjectKind.Slider ? ballPosition(o, o.EndTime) : (o.Position.X, o.Position.Y);

        private void record(double value, bool isBody = false)
        {
            result2 = result1;
            result1 = result0;
            result0 = value;

            if (value > 0)
            {
                Hits++;
                if (!isBody)
                    combo++;
            }
            else
            {
                Misses++;
                combo = 0;
            }
        }

        private void startBody(int index)
        {
            if (body == index)
                return;

            if (body >= 0)
                finishBody();

            body = index;
            checkpoint = checkpointsHit = 0;
            headHit = tracking = false;
        }

        private void finishBody()
        {
            if (current == body)
            {
                current++;
                combo = 0;
            }

            int got = checkpointsHit + (headHit ? 1 : 0), total = objects[body].Checkpoints.Length + 1;
            record(got == total ? 1 : 2 * got >= total ? 100 / 300.0 : got > 0 ? 50 / 300.0 : 0, true);
            body = -1;
            tracking = false;
        }

        private void updateTracking(double t, double cursorX, double cursorY)
        {
            var ball = ballPosition(objects[body], t);
            double radius = map.Radius * (tracking ? follow_scale : 1);
            tracking = held && length(cursorX - ball.x, cursorY - ball.y) <= radius;
        }

        /// <summary>
        /// Lets time pass with an unchanged key state while the cursor moves in a straight line.
        /// </summary>
        private void run(double from, double to, double fromX, double fromY, double toX, double toY)
        {
            double duration = Math.Max(to - from, 1e-9);
            double spinFrom = from;

            while (true)
            {
                if (current < objects.Length && body != current && objects[current].Kind == SelfLearningObjectKind.Slider && objects[current].StartTime <= to)
                    startBody(current);

                double checkpointTime = double.PositiveInfinity, endTime = double.PositiveInfinity;
                double missTime = double.PositiveInfinity, spinnerTime = double.PositiveInfinity;

                if (body >= 0)
                {
                    if (checkpoint < objects[body].Checkpoints.Length)
                        checkpointTime = objects[body].Checkpoints[checkpoint];
                    endTime = objects[body].EndTime;
                }

                if (current < objects.Length)
                {
                    if (objects[current].Kind == SelfLearningObjectKind.Spinner)
                        spinnerTime = objects[current].EndTime;
                    else
                        missTime = objects[current].StartTime + map.MehWindow;
                }

                double t = Math.Min(Math.Min(checkpointTime, endTime), Math.Min(missTime, spinnerTime));
                if (t > to)
                    break;

                if (t == checkpointTime)
                {
                    double u = Math.Min(Math.Max((t - from) / duration, 0), 1);
                    updateTracking(t, fromX + (toX - fromX) * u, fromY + (toY - fromY) * u);
                    checkpoint++;

                    if (tracking)
                    {
                        checkpointsHit++;
                        combo++;
                    }
                    else if (checkpoint < objects[body].Checkpoints.Length)
                        combo = 0;
                }
                else if (t == missTime)
                {
                    bool slider = objects[current].Kind == SelfLearningObjectKind.Slider;
                    current++;
                    if (slider)
                        combo = 0;
                    else
                        record(0);
                }
                else if (t == endTime)
                    finishBody();
                else
                {
                    addSpin(spinFrom, to, fromX, fromY, toX, toY);
                    var o = objects[current];
                    double need = Math.Floor((o.EndTime - o.StartTime) / 1000 * map.SpinsPerSecond);
                    double progress = need <= 0 ? 1 : spin / (2 * Math.PI) / need;
                    current++;
                    spin = netRotation = 0;
                    record(progress >= 1 ? 1 : progress > 0.9 ? 100 / 300.0 : progress > 0.75 ? 50 / 300.0 : 0);
                    spinFrom = to;
                }
            }

            if (body >= 0 && objects[body].StartTime <= to)
                updateTracking(to, toX, toY);

            if (current < objects.Length && objects[current].Kind == SelfLearningObjectKind.Spinner)
                addSpin(spinFrom, to, fromX, fromY, toX, toY);
        }

        private void addSpin(double from, double to, double fromX, double fromY, double toX, double toY)
        {
            double a = Math.Max(from, objects[current].StartTime), b = Math.Min(to, objects[current].EndTime);
            if (b <= a || !held)
                return;

            double delta = Math.Atan2(toY - centre_y, toX - centre_x) - Math.Atan2(fromY - centre_y, fromX - centre_x);
            delta = Math.IEEERemainder(delta, 2 * Math.PI) * (b - a) / (to - from);
            netRotation += clamp(delta, max_spin * (b - a));
            // only turning further than ever before counts, so wiggling back and forth earns nothing.
            spin = Math.Max(spin, Math.Abs(netRotation));
        }

        private void click(double t, double cursorX, double cursorY)
        {
            if (current >= objects.Length || objects[current].Kind == SelfLearningObjectKind.Spinner)
                return;

            var o = objects[current];
            double error = t - o.StartTime;

            if (length(cursorX - o.Position.X, cursorY - o.Position.Y) > map.Radius || error < -early_limit)
            {
                strayClicks++;
                return;
            }

            double distance = Math.Abs(error);
            bool hit = distance < map.MehWindow;
            if (hit)
                lastError = error;

            if (o.Kind == SelfLearningObjectKind.Slider)
            {
                startBody(current);
                current++;
                headHit = hit;
                combo = hit ? combo + 1 : 0;
            }
            else
            {
                current++;
                record(!hit ? 0 : distance < map.GreatWindow ? 1 : distance < map.OkWindow ? 100 / 300.0 : 50 / 300.0);
            }
        }

        #endregion

        #region Observing

        private void observe()
        {
            float[] o = observation;
            Array.Clear(o);

            double t = time, r = map.Radius;
            var reference = objects[Math.Min(current, objects.Length - 1)];
            double beat = reference.BeatLength;
            double phase = 2 * Math.PI * ((t - reference.StartTime) / beat);
            double sincePress = Math.Min(t - pressTime, 1000);

            o[0] = (float)(x / 256 - 1);
            o[1] = (float)(y / 192 - 1);
            o[2] = (float)vx;
            o[3] = (float)vy;
            o[4] = (float)previousVx;
            o[5] = (float)previousVy;
            o[6] = held ? 1 : 0;
            o[7] = (float)(sincePress / 1000);
            o[8] = (float)Math.Exp(-sincePress / 50);
            o[9] = (float)(r / 50);
            o[10] = (float)(map.GreatWindow / 80);
            o[11] = (float)(map.MehWindow / 200);
            o[12] = (float)(map.Preempt / 1200);
            o[13] = (float)(lastError / 50);
            o[14] = (float)result0;
            o[15] = (float)result1;
            o[16] = (float)result2;
            o[17] = (float)(Math.Min(combo, 20) / 20.0);
            o[18] = (float)(Math.Min(beat, 1500) / 1000);
            o[19] = (float)Math.Sin(phase);
            o[20] = (float)Math.Cos(phase);
            o[21] = strayClicks;

            int k = global_features;

            if (body >= 0)
            {
                var slider = objects[body];
                o[k] = 1;

                for (int q = 0; q < 4; q++)
                {
                    var ahead = ballPosition(slider, t + q * 40);
                    o[k + 1 + 2 * q] = (float)clamp((ahead.x - x) / r, 4);
                    o[k + 2 + 2 * q] = (float)clamp((ahead.y - y) / r, 4);
                }

                var ball = ballPosition(slider, t);
                o[k + 9] = tracking ? 1 : 0;
                o[k + 10] = (float)(Math.Min(slider.EndTime - t, 2000) / 1000);
                if (checkpoint < slider.Checkpoints.Length)
                    o[k + 11] = (float)(Math.Min(slider.Checkpoints[checkpoint] - t, 1000) / 200);
                o[k + 12] = length(ball.x - x, ball.y - y) < r ? 1 : 0;
                o[k + 13] = (float)(checkpointsHit / (double)Math.Max(slider.Checkpoints.Length, 1));
            }

            k += body_features;

            double fromX = x, fromY = y, fromTime = t;
            int seen = 0;

            for (int q = 0; q < objects_ahead && current + q < objects.Length; q++)
            {
                var next = objects[current + q];
                double wait = next.StartTime - t;
                if (wait > map.Preempt)
                    break;

                seen++;

                double dx = next.Position.X - x, dy = next.Position.Y - y, distance = length(dx, dy);
                double hurry = Math.Max(wait, step_length);
                var end = endPosition(next);

                o[k] = 1;
                o[k + 1 + (int)next.Kind] = 1;
                o[k + 4] = (float)(dx / 200);
                o[k + 5] = (float)(dy / 200);
                o[k + 6] = (float)clamp(dx / r, 2.5);
                o[k + 7] = (float)clamp(dy / r, 2.5);
                o[k + 8] = (float)(wait / 600);
                o[k + 9] = (float)clamp(wait / 100, 2);
                o[k + 10] = (float)clamp(wait / 20, 2);
                o[k + 11] = (float)(length(next.Position.X - fromX, next.Position.Y - fromY) / 200);
                o[k + 12] = (float)(Math.Min(next.StartTime - fromTime, 1500) / 500);
                o[k + 13] = (float)(clamp(dx / hurry, 6) / 2);
                o[k + 14] = (float)(clamp(dy / hurry, 6) / 2);
                o[k + 15] = (float)(distance < 3 * r ? distance / r - 1 : 2);
                o[k + 16] = (float)((end.x - next.Position.X) / 200);
                o[k + 17] = (float)((end.y - next.Position.Y) / 200);
                o[k + 18] = (float)(Math.Min(next.EndTime - next.StartTime, 3000) / 1000);

                if (next.Kind == SelfLearningObjectKind.Spinner)
                {
                    double need = Math.Max(Math.Floor((next.EndTime - next.StartTime) / 1000 * map.SpinsPerSecond), 1) * 2 * Math.PI;
                    o[k + 19] = q == 0 ? (float)Math.Min(spin / need, 1.5) : 0;
                    o[k + 20] = wait <= 0 ? 1 : 0;
                }

                fromX = end.x;
                fromY = end.y;
                fromTime = next.EndTime;
                k += object_features;
            }

            o[22] = seen / (float)objects_ahead;
        }

        #endregion
    }
}
