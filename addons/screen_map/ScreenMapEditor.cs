#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Quack.ScreenMap;

[Tool]
internal partial class ScreenMapEditor : VBoxContainer
{
    private ScreenMapDocument map = new();
    private bool demo;
    private bool dirty;
    private bool canSaveProject = true;
    private string projectRevision;
    private bool mapRefreshQueued;
    private ScreenMapEntry selectedScreen;
    private ScreenMapEntry scenePickerTarget;
    private readonly Dictionary<string, Texture2D> textures = new(StringComparer.Ordinal);

    private OverviewCanvas canvas;
    private OptionButton groupPicker;
    private OptionButton layouts;
    private OptionButton arrows;
    private Button zoomReset;
    private Label status;
    private Control emptyState;
    private Button save;
    private Button addScreen;
    private Button switchMap;
    private EditorFileDialog scenePicker;
    private EditorFileDialog imagePicker;
    private ConfirmationDialog confirmation;
    private Action pendingConfirmation;

    private static float UiScale => EditorInterface.Singleton.GetEditorScale();

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", (int)(6 * UiScale));
        var toolbar = new HFlowContainer { Name = "MapToolbar" };
        toolbar.AddThemeConstantOverride("h_separation", (int)(5 * UiScale));
        AddChild(toolbar);
        addScreen = AddButton(toolbar, "Add Screen…", () => ChooseScene());
        save = AddButton(toolbar, "Save Map", RequestSave);
        AddButton(toolbar, "Reload", RequestReload, "Reload the current map from disk");
        switchMap = AddButton(toolbar, "Load Demo", RequestSwitchMap);
        toolbar.AddChild(new VSeparator());
        layouts = new OptionButton { TooltipText = "Arrange the map", Name = "Layout" };
        layouts.AddItem("Connections");
        layouts.AddItem("Journey");
        layouts.AddItem("Around hub");
        layouts.AddItem("Sections");
        layouts.ItemSelected += index => canvas.SetLayoutMode((OverviewGraphLayout.Mode)index);
        toolbar.AddChild(layouts);
        arrows = new OptionButton { TooltipText = "Choose which transitions are visible", Name = "Links" };
        arrows.AddItem("All links");
        arrows.AddItem("Focused links");
        arrows.AddItem("Hide links");
        arrows.ItemSelected += index =>
        {
            canvas.SetOnlySelectedGroup(index == 1);
            canvas.ToggleLinks(index != 2);
        };
        toolbar.AddChild(arrows);
        groupPicker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(148 * UiScale, 0), Name = "Group" };
        groupPicker.ItemSelected += index =>
        {
            if (index == 0) return;
            var id = groupPicker.GetItemMetadata((int)index).AsString();
            SelectGroup(id);
            canvas.GoToFamily(id);
        };
        toolbar.AddChild(groupPicker);
        AddButton(toolbar, "Fit", () => canvas.Fit(), "Fit the full map");
        AddButton(toolbar, "Reset Layout", () => canvas.ResetLayout(), "Restore the automatic group layout");
        var zoom = new HBoxContainer();
        toolbar.AddChild(zoom);
        AddButton(zoom, "−", () => canvas.SetZoom(canvas.Zoom / 1.2f), "Zoom out");
        zoomReset = AddButton(zoom, "100%", () => canvas.SetZoom(1), "Reset zoom to 100%");
        AddButton(zoom, "+", () => canvas.SetZoom(canvas.Zoom * 1.2f), "Zoom in");

        var body = new HBoxContainer { Name = "MapBody", SizeFlagsVertical = SizeFlags.ExpandFill };
        AddChild(body);
        var surface = new Control
        {
            ClipContents = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(150 * UiScale, 0),
        };
        body.AddChild(surface);
        canvas = new OverviewCanvas { Name = "Canvas", CopyShortcutScope = this };
        surface.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        canvas.CardPressed = SelectScreen;
        canvas.GroupPressed = SelectGroup;
        canvas.CardDoubleClicked = OpenScene;
        canvas.ScreenshotCopied = copied => RefreshStatus(copied ? "Screenshot copied" : "Could not copy screenshot", !copied);
        canvas.ViewChanged = () => zoomReset.Text = $"{Math.Round(canvas.Zoom * 100)}%";
        canvas.LayoutChanged = () => layouts.Select((int)canvas.LayoutMode);
        canvas.FamilyVisibilityChanged = (id, visible) =>
        {
            if (selectedScreen != null && id == GroupId(selectedScreen)) groupLinks?.SetPressedNoSignal(visible);
        };
        arrows.Select(canvas.OnlySelectedGroup ? 1 : 0);
        canvas.ToggleLinks(true);
        canvas.ViewChanged();

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        surface.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var empty = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(220 * UiScale, 0) };
        center.AddChild(empty);
        emptyState = center;
        var headline = AddLabel(empty, "Your screen map is empty", 19);
        headline.HorizontalAlignment = HorizontalAlignment.Center;
        var description = AddLabel(empty, "Add a screen from a project scene, or load the demo to explore a map.");
        description.HorizontalAlignment = HorizontalAlignment.Center;

        BuildInspector(body);
        status = new Label { Name = "MapStatus", TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        AddChild(status);
        scenePicker = CreateFilePicker("Add Screen", "*.tscn, *.scn ; Godot scenes", SetScene);
        imagePicker = CreateFilePicker("Choose a Screenshot", "*.png ; PNG images", AssignImage);
        confirmation = new ConfirmationDialog();
        confirmation.Confirmed += () =>
        {
            var action = pendingConfirmation;
            pendingConfirmation = null;
            action?.Invoke();
        };
        confirmation.Canceled += () => pendingConfirmation = null;
        AddChild(confirmation);
        LoadMap(false);
    }

    private EditorFileDialog CreateFilePicker(string title, string filter, Action<string> selected)
    {
        var dialog = new EditorFileDialog
        {
            Title = title,
            Access = EditorFileDialog.AccessEnum.Resources,
            FileMode = EditorFileDialog.FileModeEnum.OpenFile,
        };
        dialog.AddFilter(filter);
        dialog.FileSelected += path => selected(path);
        AddChild(dialog);
        return dialog;
    }

    private void RequestSwitchMap() => DiscardIfDirty(() => LoadMap(!demo));
    private void RequestReload() => DiscardIfDirty(() => LoadMap(demo));

    private void DiscardIfDirty(Action action)
    {
        if (dirty)
            Confirm("Discard Changes?", "Reloading from disk will discard the unsaved changes in this screen map.", "Discard Changes", action);
        else
            action();
    }

    private void Confirm(string title, string message, string accept, Action action)
    {
        pendingConfirmation = action;
        confirmation.Title = title;
        confirmation.DialogText = message;
        confirmation.OkButtonText = accept;
        confirmation.PopupCentered();
    }

    private void LoadMap(bool loadDemo)
    {
        try
        {
            var path = loadDemo ? ScreenMapStorage.DemoPath : ScreenMapStorage.ProjectPath;
            string revision = null;
            var loaded = loadDemo || FileAccess.FileExists(path)
                ? ScreenMapStorage.Load(path, out revision)
                : new ScreenMapDocument();
            map = loaded;
            demo = loadDemo;
            if (!demo) projectRevision = revision;
            dirty = false;
            canSaveProject = true;
            SelectScreen(null);
            textures.Clear();
            LoadLayout(path);
            RefreshMap();
            canvas.Fit();
            RefreshStatus();
        }
        catch (Exception error)
        {
            if (!loadDemo && !demo) canSaveProject = false;
            RefreshStatus($"Could not load the map. {error.Message}", true);
        }
    }

    private void RequestSave()
    {
        if (!demo)
        {
            SaveMap(projectRevision);
            return;
        }

        try
        {
            var revision = ScreenMapStorage.GetRevision(ScreenMapStorage.ProjectPath);
            if (revision != null)
                Confirm("Replace Project Map?", "Save this demo draft over the existing project map?", "Replace Project Map", () => SaveMap(revision));
            else
                SaveMap(null);
        }
        catch (Exception error)
        {
            RefreshStatus($"Could not read the project map. {error.Message}", true);
        }
    }

    private void SaveMap(string expectedRevision)
    {
        try
        {
            projectRevision = ScreenMapStorage.Save(ScreenMapStorage.ProjectPath, map, expectedRevision);
            if (demo)
            {
                demo = false;
                LoadLayout(ScreenMapStorage.ProjectPath);
                canvas.Arrange();
            }
            dirty = false;
            RefreshStatus("Saved screen_map.json");
        }
        catch (Exception error)
        {
            RefreshStatus($"Could not save the map. {error.Message}", true);
        }
    }

    private void LoadLayout(string path)
    {
        var initialLayout = path == ScreenMapStorage.DemoPath
            ? OverviewGraphLayout.Mode.Sections : OverviewGraphLayout.Mode.Connections;
        canvas.UseLayoutKey(path, initialLayout);
        if (canvas.ShowLinks) arrows.Select(canvas.OnlySelectedGroup ? 1 : 0);
    }

    private void RefreshStatus(string message = null, bool error = false)
    {
        var label = demo ? "Demo draft" : "Project map";
        var description = $"{label}   ·   {map.Screens.Count} screens   ·   {map.Routes.Count} transitions";
        if (dirty) description += "   ·   Unsaved changes";
        if (!string.IsNullOrEmpty(message)) description += $"   ·   {message}";
        status.Text = description;
        status.TooltipText = description;
        if (error)
            status.AddThemeColorOverride("font_color", GetThemeColor("error_color", "Editor"));
        else
            status.RemoveThemeColorOverride("font_color");
        addScreen.Disabled = !canSaveProject;
        save.Text = demo ? "Save as Project Map" : "Save Map";
        save.Disabled = !canSaveProject || (!dirty && !demo);
        switchMap.Text = demo ? "Project Map" : "Load Demo";
    }

    private void MarkChanged(bool arrange = false)
    {
        dirty = true;
        RefreshStatus();
        if (!arrange || mapRefreshQueued) return;
        mapRefreshQueued = true;
        Callable.From(() =>
        {
            if (!mapRefreshQueued || !IsInsideTree()) return;
            RefreshMap();
        }).CallDeferred();
    }

    private static string SectionTitle(ScreenMapEntry screen) => string.IsNullOrWhiteSpace(screen.Section) ? "Screens" : screen.Section.Trim();
    private static string DisplayTitle(ScreenMapEntry screen) => string.IsNullOrWhiteSpace(screen.Title) ? "Untitled Screen" : screen.Title.Trim();
    private static string GroupId(ScreenMapEntry screen)
    {
        if (string.IsNullOrWhiteSpace(screen.Group)) return "screen:" + screen.Id.Sha256Text();
        var section = SectionTitle(screen);
        return "group:" + ($"{section.Length}:{section}{screen.Group.Trim()}").Sha256Text();
    }

    private void RefreshMap()
    {
        mapRefreshQueued = false;
        canvas.FinishInteraction();
        var selectedGroup = canvas.SelectedFamilyId;
        canvas.Cards.Clear();
        canvas.Families.Clear();
        canvas.Links.Clear();
        var familyByScreen = new Dictionary<string, OverviewCanvas.Family>(StringComparer.Ordinal);
        foreach (var group in map.Screens.GroupBy(GroupId))
        {
            var first = group.First();
            var section = SectionTitle(first);
            var title = string.IsNullOrWhiteSpace(first.Group) ? DisplayTitle(first) : first.Group.Trim();
            var family = new OverviewCanvas.Family { Id = group.Key, Title = title, Section = section, AutoIndex = canvas.Families.Count };
            canvas.Families.Add(family);
            foreach (var screen in group)
            {
                var stateTitle = DisplayTitle(screen);
                var card = new OverviewCanvas.Card
                {
                    Source = screen, Title = stateTitle,
                    VariantTitle = stateTitle == title ? "" : stateTitle,
                    Group = section, FamilyId = family.Id, FamilyTitle = title, Family = family,
                    Texture = ReadTexture(screen.ImagePath),
                };
                canvas.Cards.Add(card);
                family.Cards.Add(card);
                familyByScreen.Add(screen.Id, family);
            }
        }

        foreach (var routes in map.Routes.GroupBy(route => (familyByScreen[route.From], familyByScreen[route.To])))
        {
            var (source, target) = routes.Key;
            if (source != target)
                canvas.Links.Add(new OverviewCanvas.Link { From = source, To = target, RouteCount = routes.Count() });
        }

        canvas.Arrange();
        if (selectedScreen != null) canvas.SelectedSource = selectedScreen;
        else canvas.SelectFamily(selectedGroup);
        if (groupLinks != null && selectedScreen != null)
            groupLinks.SetPressedNoSignal(canvas.FamilyLinksVisible(GroupId(selectedScreen)));
        emptyState.Visible = map.Screens.Count == 0;
        groupPicker.Disabled = emptyState.Visible;
        groupPicker.Clear();
        groupPicker.AddItem("Go to Group…");
        foreach (var family in canvas.Families.OrderBy(family => family.AutoIndex))
        {
            groupPicker.AddItem($"{family.Section} / {family.Title}");
            groupPicker.SetItemMetadata(groupPicker.ItemCount - 1, family.Id);
        }
        UpdateGroupPicker();
    }

    private void UpdateGroupPicker()
    {
        if (groupPicker.ItemCount == 0) return;
        groupPicker.Select(0);
        for (var i = 1; i < groupPicker.ItemCount; i++)
        {
            if (groupPicker.GetItemMetadata(i).AsString() != canvas.SelectedFamilyId) continue;
            groupPicker.Select(i);
            break;
        }
    }

    private void ChooseScene(ScreenMapEntry screen = null)
    {
        scenePickerTarget = screen;
        scenePicker.Title = screen == null ? "Add Screen" : "Change Scene";
        if (screen != null && IsScene(screen.ScenePath)) scenePicker.CurrentPath = screen.ScenePath;
        scenePicker.PopupCenteredRatio(0.65f);
    }

    private void SetScene(string path)
    {
        if (!IsScene(path))
        {
            RefreshStatus("Choose a Godot scene from this project.", true);
            return;
        }
        var target = scenePickerTarget;
        scenePickerTarget = null;
        if (target != null)
        {
            if (!map.Screens.Contains(target) || target.ScenePath == path) return;
            target.ScenePath = path;
            MarkChanged();
            RefreshInspector();
            return;
        }
        var screen = new ScreenMapEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = path.GetFile().GetBaseName().Replace('_', ' ').Replace('-', ' ').Capitalize(),
            ScenePath = path,
        };
        map.Screens.Add(screen);
        MarkChanged();
        RefreshMap();
        SelectScreen(screen);
        canvas.GoToFamily(GroupId(screen));
    }

    private void SelectScreen(ScreenMapEntry screen)
    {
        selectedScreen = screen;
        canvas.SelectedSource = screen;
        UpdateGroupPicker();
        RefreshInspector();
    }

    private void SelectGroup(string id)
    {
        selectedScreen = null;
        canvas.SelectFamily(id);
        UpdateGroupPicker();
        RefreshInspector();
    }

    private static bool IsScene(string path) => !string.IsNullOrEmpty(path) && ResourceLoader.Exists(path, "PackedScene");

    private void OpenScene(ScreenMapEntry screen)
    {
        if (!IsScene(screen.ScenePath))
        {
            RefreshStatus("The selected screen needs a valid Godot scene path.", true);
            return;
        }
        EditorInterface.Singleton.OpenSceneFromPath(screen.ScenePath);
    }

    private Texture2D ReadTexture(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (textures.TryGetValue(path, out var cached)) return cached;
        if (!ResourceLoader.Exists(path, "Texture2D")) return null;
        var texture = ResourceLoader.Load<Texture2D>(path);
        if (texture != null) textures.Add(path, texture);
        return texture;
    }

    private static Button AddButton(Node parent, string text, Action pressed, string tooltip = "")
    {
        var button = new Button { Text = text, TooltipText = tooltip };
        button.Pressed += pressed;
        parent.AddChild(button);
        return button;
    }

    private static Label AddLabel(Node parent, string text, int fontSize = 0)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        if (fontSize > 0) label.AddThemeFontSizeOverride("font_size", (int)(fontSize * UiScale));
        parent.AddChild(label);
        return label;
    }
}
#endif
