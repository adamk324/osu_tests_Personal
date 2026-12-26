// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Replays.SelfLearning;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osuTK.Graphics;

namespace osu.Game.Rulesets.Osu.UI
{
    /// <summary>
    /// Shows what the self-learning AI has to say about its misses.
    /// </summary>
    public partial class SelfLearningCommentDisplay : CompositeDrawable
    {
        private const double display_duration = 2600;

        /// <summary>The most recent comment, or an empty string if there has not been one.</summary>
        public string CurrentComment { get; private set; } = string.Empty;

        private readonly DrawableRuleset drawableRuleset;
        private readonly SelfLearningCommentator commentator;

        private OsuSpriteText text = null!;

        public SelfLearningCommentDisplay(DrawableRuleset drawableRuleset, SelfLearningStage stage)
        {
            this.drawableRuleset = drawableRuleset;
            commentator = new SelfLearningCommentator(stage);
        }

        [BackgroundDependencyLoader]
        private void load(OsuColour colours)
        {
            // low enough to stay clear of most objects, and above the song progress display.
            Anchor = Anchor.BottomCentre;
            Origin = Anchor.BottomCentre;
            Y = -75;
            AutoSizeAxes = Axes.Both;
            Masking = true;
            CornerRadius = 10;
            Alpha = 0;

            InternalChildren = new Drawable[]
            {
                new Box
                {
                    RelativeSizeAxes = Axes.Both,
                    Colour = Color4.Black,
                    Alpha = 0.7f,
                },
                new FillFlowContainer
                {
                    AutoSizeAxes = Axes.Both,
                    Direction = FillDirection.Horizontal,
                    Padding = new MarginPadding { Horizontal = 16, Vertical = 8 },
                    Spacing = new osuTK.Vector2(8, 0),
                    Children = new Drawable[]
                    {
                        new OsuSpriteText
                        {
                            Text = "AI:",
                            Font = OsuFont.GetFont(size: 24, weight: FontWeight.Bold),
                            Colour = colours.Yellow,
                        },
                        text = new OsuSpriteText { Font = OsuFont.GetFont(size: 24, weight: FontWeight.SemiBold) },
                    }
                }
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            drawableRuleset.NewResult += onNewResult;
            drawableRuleset.RevertResult += onRevertResult;
        }

        private void onNewResult(JudgementResult result)
        {
            if (result.Type.IncreasesCombo())
                commentator.OnHit();
            else if (result.Type.BreaksCombo())
            {
                string? comment = commentator.OnMiss(getKind(result.HitObject), result.HitObject.GetEndTime());
                if (comment != null)
                    show(comment);
            }
        }

        private void onRevertResult(JudgementResult result)
        {
            commentator.Reset();
            this.FadeOut(100);
        }

        private static SelfLearningMissKind getKind(HitObject hitObject)
        {
            switch (hitObject)
            {
                case Spinner:
                    return SelfLearningMissKind.Spinner;

                case SliderTick:
                case SliderEndCircle:
                    return SelfLearningMissKind.SliderPart;

                default:
                    return SelfLearningMissKind.Circle;
            }
        }

        private void show(string comment)
        {
            CurrentComment = comment;
            text.Text = comment;

            this.FadeIn(80).ScaleTo(1.08f).ScaleTo(1, 250, Easing.OutQuint)
                .Delay(display_duration).FadeOut(300);
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);

            drawableRuleset.NewResult -= onNewResult;
            drawableRuleset.RevertResult -= onRevertResult;
        }
    }
}
