// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Replays.SelfLearning;

namespace osu.Game.Rulesets.Osu.Mods
{
    /// <summary>
    /// Watch a neural network that taught itself to play. As with all <see cref="ModAutoplay"/>s, the result is a
    /// replay which is not user-playable, never submitted and not available in multiplayer.
    /// </summary>
    public class OsuModSelfLearningAI : ModAutoplay
    {
        public override string Name => "Self-learning AI";
        public override string Acronym => "AI";
        public override IconUsage? Icon => FontAwesome.Solid.Brain;
        public override LocalisableString Description => "Watch a neural network that taught itself to play. Unlike autoplay, it can miss.";

        [SettingSource("Stage", "How far into its training the AI is.")]
        public Bindable<SelfLearningStage> Stage { get; } = new Bindable<SelfLearningStage>(SelfLearningStage.Master);

        public override Type[] IncompatibleMods => base.IncompatibleMods.Concat(new[]
        {
            typeof(OsuModAutoplay), typeof(OsuModMagnetised), typeof(OsuModRepel), typeof(OsuModAutopilot), typeof(OsuModSpunOut),
            typeof(OsuModAlternate), typeof(OsuModSingleTap), typeof(OsuModWiggle), typeof(OsuModDepth), typeof(ModTimeRamp)
        }).ToArray();

        public override ModReplayData CreateReplayData(IBeatmap beatmap, IReadOnlyList<Mod> mods)
            => new ModReplayData(new SelfLearningAutoGenerator(beatmap, mods, SelfLearningNetwork.Load(Stage.Value), Stage.Value == SelfLearningStage.Untrained).Generate(), new ModCreatedUser { Username = $"Self-learning AI ({Stage.Value})" });
    }
}
