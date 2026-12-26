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
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Replays.SelfLearning;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Osu.Mods
{
    /// <summary>
    /// Watch a neural network that taught itself to play. As with all <see cref="ModAutoplay"/>s, the result is a
    /// replay which is not user-playable, never submitted and not available in multiplayer.
    /// </summary>
    public class OsuModSelfLearningAI : ModAutoplay, IApplicableToDrawableRuleset<OsuHitObject>
    {
        public override string Name => "Self-learning AI";
        public override string Acronym => "AI";
        public override IconUsage? Icon => FontAwesome.Solid.Brain;
        public override LocalisableString Description => "Watch a neural network that taught itself to play. Unlike autoplay, it can miss.";

        [SettingSource("Stage", "How far into its training the AI is. Learning improves as you play it.")]
        public Bindable<SelfLearningStage> Stage { get; } = new Bindable<SelfLearningStage>(SelfLearningStage.Master);

        [SettingSource("Comment on misses", "The AI says what it thinks about its misses. Contains swearing.")]
        public BindableBool Comments { get; } = new BindableBool(true);

        public override Type[] IncompatibleMods => base.IncompatibleMods.Concat(new[]
        {
            typeof(OsuModAutoplay), typeof(OsuModMagnetised), typeof(OsuModRepel), typeof(OsuModAutopilot), typeof(OsuModSpunOut),
            typeof(OsuModAlternate), typeof(OsuModSingleTap), typeof(OsuModWiggle), typeof(OsuModDepth), typeof(ModTimeRamp)
        }).ToArray();

        public void ApplyToDrawableRuleset(DrawableRuleset<OsuHitObject> drawableRuleset)
        {
            if (!Comments.Value)
                return;

            var metadata = drawableRuleset.Beatmap.Metadata;

            drawableRuleset.Overlays.Add(new SelfLearningCommentDisplay(drawableRuleset, Stage.Value, $"{metadata.Artist} - {metadata.Title}")
            {
                // stay readable when combined with flashlight.
                Depth = float.NegativeInfinity
            });
        }

        public override ModReplayData CreateReplayData(IBeatmap beatmap, IReadOnlyList<Mod> mods)
        {
            var stage = Stage.Value;

            if (stage == SelfLearningStage.Learning)
                new SelfLearningProgress().RecordPlay(beatmap.BeatmapInfo);

            var generator = new SelfLearningAutoGenerator(beatmap, mods, SelfLearningNetwork.Load(stage), stage == SelfLearningStage.Untrained);
            return new ModReplayData(generator.Generate(), new ModCreatedUser { Username = $"Self-learning AI ({stage})" });
        }
    }
}
