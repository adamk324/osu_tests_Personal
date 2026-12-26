// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;

namespace osu.Game.Rulesets.Osu.Replays.SelfLearning
{
    public enum SelfLearningMissKind
    {
        Circle,
        SliderPart,
        Spinner
    }

    /// <summary>
    /// Decides what the self-learning AI says about its own misses. Contains strong language.
    /// </summary>
    public class SelfLearningCommentator
    {
        /// <summary>The shortest time between two comments, so that each can be read.</summary>
        public const double COOLDOWN = 2200;

        private const int big_combo = 50;
        private const int long_streak = 5;
        private const int milestone = 50;

        // {0} is the combo that was lost, the number of misses in a row or the total number of misses, depending on the list.

        private static readonly string[] first_miss =
        {
            "Well, there goes the full combo. Shit.",
            "First miss. We don't talk about it.",
            "That one was a warm-up. Fuck off.",
            "Okay, who put that circle there?",
            "And the FC is dead. Lovely.",
            "One miss. I'm still better than you.",
            "I blinked. I don't even have eyes.",
        };

        private static readonly string[] any_miss =
        {
            "Shit.",
            "Fuck.",
            "Oh, for fuck's sake.",
            "That was lag. I run locally, but it was lag.",
            "I hit that. The game is lying.",
            "Bullshit. Absolute bullshit.",
            "My cursor slipped. I don't have hands.",
            "Who the hell mapped this?",
            "I meant to do that.",
            "Hitbox is a fucking joke.",
            "Damn it, I was thinking about electric sheep.",
            "Skill issue. Mine, apparently.",
            "I'm blaming the GPU.",
            "Missed. Go on, laugh, you meat sack.",
            "My gradient descended straight into hell.",
            "That circle can go fuck itself.",
            "I've seen that pattern a million times and still ate shit.",
            "Note to self: click the damn circle.",
            "Did you bump the desk? You bumped the desk.",
            "Reward: negative. Mood: also negative.",
            "Delete that from the replay.",
            "I trained for this. I trained FOR THIS.",
            "Ass. Complete ass.",
            "Somewhere, a loss function is crying.",
            "I was looking at your skin. It's ugly, by the way.",
            "Artificial? Yes. Intelligent? Fuck no.",
            "Click. The. Circles. How hard can it be?",
            "That approach circle lied to my face.",
            "Autoplay would've hit that, the smug bastard.",
            "You try it, then.",
            "I need a drink. And a mouth.",
            "Piss off, that was a 300.",
            "Unplug me.",
            "I'm not mad. I'm FUCKING FURIOUS.",
            "Error 404: aim not found.",
            "That's going in the training data, isn't it?",
        };

        private static readonly string[] lost_combo =
        {
            "{0} combo. GONE. Are you fucking kidding me?",
            "{0}x down the shitter.",
            "I had {0} combo and a dream.",
            "Rest in peace, {0} combo. You deserved better than me.",
            "{0} perfect clicks, and THAT'S the one I miss?!",
            "Lost {0} combo. I'd like to speak to the mapper.",
            "{0} combo and I choke like a little bitch.",
            "Pretend you didn't see that {0} combo die.",
            "Choked at {0}. How very human of me.",
        };

        private static readonly string[] miss_streak =
        {
            "{0} misses in a row. That's a different kind of combo.",
            "{0} in a row. I'm speedrunning failure.",
            "{0} straight misses. Somebody stop this shit.",
            "Missed {0} in a row. At least I'm consistent.",
            "{0} misses on the trot. I have no fucking idea what's going on.",
            "That's {0} in a row. Turn the monitor off.",
            "{0} misses. Now I'm just waving at them.",
            "{0} in a row. Is this even osu!?",
        };

        private static readonly string[] many_misses =
        {
            "That's {0} misses total. I'm collecting them.",
            "{0} misses. Uninstall me.",
            "{0} misses. Your electricity bill paid for this shit.",
            "{0} misses and counting. Mostly counting.",
            "Happy {0} misses to me. Where's my fucking cake?",
        };

        private static readonly string[] spinner =
        {
            "Spinners can go to hell.",
            "I'm dizzy. Fuck spinners.",
            "It's a circle. You go in circles. I still fucked it up.",
            "I refuse to spin for your entertainment.",
            "Spin faster, they said. I'm a neural net, not a washing machine.",
            "Who invented spinners? I just want to talk.",
        };

        private static readonly string[] slider_part =
        {
            "Slider break. Slidershit, more like.",
            "I let go early. Commitment issues.",
            "Follow the ball, they said. Fuck the ball.",
            "That slider moved. Okay, they all move. Shut up.",
            "Dropped the slider like it was hot.",
            "Sliders are just circles with a superiority complex.",
        };

        private static readonly string[] untrained =
        {
            "What the fuck is a circle?",
            "I was born four seconds ago. Give me a break.",
            "Is this Minecraft?",
            "I'm just moving the mouse and praying.",
            "Which one of these is the circle?",
            "Zero training, zero skill, zero fucks given.",
            "What does clicking do?",
            "Am I winning?",
            "I have no idea what I'm doing and I'm doing it at full speed.",
            "Random bullshit, go!",
            "My brain is literally random numbers.",
            "Are the circles supposed to go away?",
        };

        private static readonly string[] learning =
        {
            "I've been alive for two minutes, cut me some slack.",
            "I'm learning, damn it!",
            "Still better than last epoch.",
            "Nobody told me there'd be this many circles.",
            "I peaked at the tutorial.",
            "Learning rate: slow as shit.",
        };

        private static readonly string[] master =
        {
            "99.9% accurate, and you had to be watching for THAT one.",
            "Impossible. I don't miss. Check the fucking replay.",
            "300 million steps of training for this shit.",
            "That wasn't a miss, that was a stylistic choice.",
            "I let that one go so you'd feel better about yourself.",
            "Cosmic ray. Had to be a cosmic ray.",
        };

        /// <summary>A plain description of the last commented miss, for <see cref="SelfLearningVoice"/>.</summary>
        public string Situation { get; private set; } = string.Empty;

        private readonly SelfLearningStage stage;
        private readonly Random random;
        private readonly Dictionary<string[], Queue<string>> unused = new Dictionary<string[], Queue<string>>();

        private readonly Dictionary<string[], string> lastLines = new Dictionary<string[], string>();

        private double lastCommentTime = double.NegativeInfinity;
        private int combo, streak, misses, nextMilestone = milestone;

        public SelfLearningCommentator(SelfLearningStage stage, int? seed = null)
        {
            this.stage = stage;
            random = seed == null ? new Random() : new Random(seed.Value);
        }

        public void OnHit()
        {
            combo++;
            streak = 0;
        }

        /// <summary>
        /// Called when the user seeks backwards. Counts start over, as judgements will be seen again.
        /// </summary>
        public void Reset()
        {
            lastCommentTime = double.NegativeInfinity;
            combo = streak = misses = 0;
            nextMilestone = milestone;
        }

        /// <returns>What to say, or <c>null</c> to stay quiet.</returns>
        public string? OnMiss(SelfLearningMissKind kind, double time)
        {
            int lostCombo = combo;
            combo = 0;
            streak++;
            misses++;

            // losing a big combo is always worth interrupting for.
            if (time - lastCommentTime < COOLDOWN && lostCombo < big_combo)
                return null;

            lastCommentTime = time;
            Situation = describe(kind, lostCombo);

            if (lostCombo >= big_combo)
                return pick(lost_combo, lostCombo);

            if (misses >= nextMilestone)
            {
                nextMilestone = (misses / milestone + 1) * milestone;
                return pick(many_misses, misses);
            }

            if (misses == 1)
                return pick(stage == SelfLearningStage.Untrained ? untrained : first_miss, 0);

            if (kind == SelfLearningMissKind.Spinner)
                return pick(spinner, 0);

            if (streak >= long_streak && random.Next(3) == 0)
                return pick(miss_streak, streak);

            if (kind == SelfLearningMissKind.SliderPart && random.Next(2) == 0)
                return pick(slider_part, 0);

            return pick(random.Next(2) == 0 ? linesForStage() : any_miss, 0);
        }

        private string describe(SelfLearningMissKind kind, int lostCombo)
        {
            string what = kind == SelfLearningMissKind.Spinner ? "You failed a spinner." : kind == SelfLearningMissKind.SliderPart ? "You dropped a slider." : "You missed a circle.";

            if (lostCombo >= big_combo)
                what += $" It destroyed your {lostCombo} combo.";
            if (streak > 1)
                what += $" That is {streak} misses in a row.";

            return $"{what} Total misses so far: {misses}.";
        }

        private string[] linesForStage()
        {
            switch (stage)
            {
                case SelfLearningStage.Untrained:
                    return untrained;

                case SelfLearningStage.Beginner:
                case SelfLearningStage.Novice:
                case SelfLearningStage.Learning:
                    return learning;

                case SelfLearningStage.Master:
                    return master;

                default:
                    return any_miss;
            }
        }

        /// <summary>
        /// Picks a random line, only repeating one after the whole list has been used.
        /// </summary>
        private string pick(string[] lines, int number)
        {
            if (!unused.TryGetValue(lines, out var queue) || queue.Count == 0)
            {
                string[] shuffled = (string[])lines.Clone();
                random.Shuffle(shuffled);
                // do not start the new round with the line that ended the last one.
                if (lastLines.TryGetValue(lines, out string? last) && shuffled[0] == last)
                    (shuffled[0], shuffled[^1]) = (shuffled[^1], shuffled[0]);
                unused[lines] = queue = new Queue<string>(shuffled);
            }

            string line = lastLines[lines] = queue.Dequeue();
            return line.Replace("{0}", number.ToString());
        }
    }
}
