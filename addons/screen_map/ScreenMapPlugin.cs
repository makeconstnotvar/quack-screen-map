#if TOOLS
using Godot;

namespace Quack.ScreenMap;

[Tool]
public partial class ScreenMapPlugin : EditorPlugin
{
    private ScreenMapEditor editor;

    public override void _EnterTree()
    {
        editor = new ScreenMapEditor
        {
            Name = "QuackScreenMap",
            Visible = false,
            AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        EditorInterface.Singleton.GetEditorMainScreen().AddChild(editor);
        editor.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
    }

    public override void _ExitTree()
    {
        editor?.QueueFree();
        editor = null;
    }

    public override bool _HasMainScreen() => true;
    public override string _GetPluginName() => "Screen Map";
    public override Texture2D _GetPluginIcon() => EditorInterface.Singleton.GetBaseControl().GetThemeIcon("GraphEdit", "EditorIcons");

    public override void _MakeVisible(bool visible)
    {
        if (editor == null) return;
        editor.Visible = visible;
    }
}
#endif
