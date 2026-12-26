// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Threading;
using System.Threading.Tasks;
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

        private readonly SelfLearningVoice voice;
        private readonly CancellationTokenSource disposal = new CancellationTokenSource();

        private volatile bool voiceAvailable;
        private int lastRequest;

        private OsuSpriteText text = null!;

        public SelfLearningCommentDisplay(DrawableRuleset drawableRuleset, SelfLearningStage stage, string map)
        {
            this.drawableRuleset = drawableRuleset;
            commentator = new SelfLearningCommentator(stage);
            voice = new SelfLearningVoice(stage, map);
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
            // replies from the model are scheduled while hidden, which requires being updated.
            AlwaysPresent = true;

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
                        text = new TruncatingSpriteText
                        {
                            Font = OsuFont.GetFont(size: 24, weight: FontWeight.SemiBold),
                            MaxWidth = 1100,
                        },
                    }
                }
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            drawableRuleset.NewResult += onNewResult;
            drawableRuleset.RevertResult += onRevertResult;

            // checked once per play: without a model running, the written lines are shown with no delay.
            Task.Run(async () => voiceAvailable = await voice.IsAvailableAsync(disposal.Token).ConfigureAwait(false));
        }

        private void onNewResult(JudgementResult result)
        {
            if (result.Type.IncreasesCombo())
                commentator.OnHit();
            else if (result.Type.BreaksCombo())
            {
                string? comment = commentator.OnMiss(getKind(result.HitObject), result.HitObject.GetEndTime());
                if (comment != null)
                    say(comment);
            }
        }

        private void onRevertResult(JudgementResult result)
        {
            lastRequest++;
            commentator.Reset();
            this.FadeOut(100);
        }

        /// <summary>
        /// Shows what the language model says, or <paramref name="writtenLine"/> if it is not running or too slow.
        /// </summary>
        private void say(string writtenLine)
        {
            int request = ++lastRequest;

            if (!voiceAvailable)
            {
                show(writtenLine);
                return;
            }

            string situation = commentator.Situation;

            Task.Run(async () =>
            {
                string? generated = await voice.CommentAsync(situation, disposal.Token).ConfigureAwait(false);

                Schedule(() =>
                {
                    // a newer miss or a seek has made this one outdated.
                    if (request == lastRequest)
                        show(generated ?? writtenLine);
                });
            });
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
            disposal.Cancel();
            base.Dispose(isDisposing);

            drawableRuleset.NewResult -= onNewResult;
            drawableRuleset.RevertResult -= onRevertResult;
        }
    }
}
