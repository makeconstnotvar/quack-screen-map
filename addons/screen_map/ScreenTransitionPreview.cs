#if TOOLS
using Godot;

namespace Quack.ScreenMap;

[Tool]
internal partial class ScreenTransitionPreview : AcceptDialog
{
    public const string Instant = "Instant";
    private const string Crossfade = "Crossfade";
    private const string DipToBlack = "Fade through black";
    private const string SlideLeft = "Slide left";
    private const string SlideRight = "Slide right";
    public static readonly string[] Effects = { Instant, Crossfade, DipToBlack, SlideLeft, SlideRight };

    private Control stage;
    private TextureRect sourceImage;
    private TextureRect targetImage;
    private ColorRect shade;
    private Label caption;
    private Texture2D source;
    private Texture2D target;
    private Tween tween;
    private string effect;
    private float duration;

    public override void _Ready()
    {
        OkButtonText = "Close";
        AddButton("Replay", false, "replay");
        CustomAction += action => { if (action == "replay") Play(); };
        VisibilityChanged += () => { if (!Visible) StopPreview(); };
        var layout = new VBoxContainer();
        AddChild(layout);
        caption = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        layout.AddChild(caption);
        var scale = EditorInterface.Singleton.GetEditorScale();
        stage = new Control { ClipContents = true, CustomMinimumSize = new Vector2(270, 260) * scale, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        layout.AddChild(stage);
        AddLayer(new ColorRect { Color = new Color("171d25") });
        sourceImage = CreateImage();
        targetImage = CreateImage();
        shade = new ColorRect { Color = Colors.Black };
        AddLayer(shade);
    }

    public void ShowTransition(string from, string to, Texture2D fromImage, Texture2D toImage, ScreenMapRoute route)
    {
        if (fromImage == null || toImage == null) return;
        Title = "Transition Preview";
        caption.Text = $"{from} → {to}";
        caption.ClipText = true;
        caption.TooltipText = caption.Text;
        source = fromImage;
        target = toImage;
        effect = route.Effect;
        duration = route.Duration;
        var scale = EditorInterface.Singleton.GetEditorScale();
        PopupCenteredClamped(new Vector2I((int)(460 * scale), (int)(640 * scale)), 0.85f);
        Callable.From(() => { if (Visible) Play(); }).CallDeferred();
    }

    private TextureRect CreateImage()
    {
        var image = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
        AddLayer(image);
        return image;
    }

    private void AddLayer(Control layer)
    {
        layer.MouseFilter = Control.MouseFilterEnum.Ignore;
        stage.AddChild(layer);
        layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
    }

    private void Play()
    {
        StopPreview();
        sourceImage.Texture = source;
        targetImage.Texture = target;
        sourceImage.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        targetImage.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        sourceImage.Show();
        targetImage.Show();
        targetImage.Modulate = Colors.White;
        shade.Modulate = new Color(1, 1, 1, 0);
        if (duration <= 0 || effect == Instant)
        {
            sourceImage.Hide();
            return;
        }

        tween = CreateTween();
        tween.SetTrans(Tween.TransitionType.Sine);
        tween.SetEase(Tween.EaseType.InOut);
        switch (effect)
        {
            case DipToBlack:
                targetImage.Hide();
                tween.TweenProperty(shade, "modulate:a", 1f, duration / 2);
                tween.TweenCallback(Callable.From(() =>
                {
                    targetImage.Show();
                    sourceImage.Hide();
                }));
                tween.TweenProperty(shade, "modulate:a", 0f, duration / 2);
                break;
            case SlideLeft:
            case SlideRight:
                var travel = stage.Size.X * (effect == SlideLeft ? 1 : -1);
                targetImage.Position = new Vector2(travel, 0);
                tween.TweenProperty(targetImage, "position:x", 0f, duration);
                tween.Parallel().TweenProperty(sourceImage, "position:x", -travel, duration);
                break;
            default:
                targetImage.Modulate = new Color(1, 1, 1, 0);
                tween.TweenProperty(targetImage, "modulate:a", 1f, duration);
                break;
        }
        tween.TweenCallback(Callable.From(() => sourceImage.Hide()));
    }

    private void StopPreview()
    {
        if (tween != null && tween.IsValid()) tween.Kill();
        tween = null;
    }
}
#endif
