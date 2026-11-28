#if TOOLS
using System;
using System.Linq;
using Godot;

namespace Quack.ScreenMap;

internal partial class ScreenMapEditor
{
    private PanelContainer inspector;
    private VBoxContainer inspectorContent;
    private CheckButton groupLinks;
    private ScreenTransitionPreview preview;

    private void BuildInspector(Node parent)
    {
        inspector = new PanelContainer { Name = "ScreenInspector", CustomMinimumSize = new Vector2(342 * UiScale, 0), Visible = false };
        parent.AddChild(inspector);
        var inset = new MarginContainer();
        foreach (var side in new[] { "left", "right", "top", "bottom" })
            inset.AddThemeConstantOverride("margin_" + side, (int)(12 * UiScale));
        inspector.AddChild(inset);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        inset.AddChild(scroll);
        inspectorContent = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        inspectorContent.AddThemeConstantOverride("separation", (int)(6 * UiScale));
        scroll.AddChild(inspectorContent);
        preview = new ScreenTransitionPreview();
        AddChild(preview);
    }

    private void RefreshInspector(ScreenMapRoute selectedRoute = null)
    {
        ClearChildren(inspectorContent);
        groupLinks = null;
        inspector.Visible = selectedScreen != null;
        if (selectedScreen == null) return;

        var screen = selectedScreen;
        var header = new HBoxContainer();
        inspectorContent.AddChild(header);
        var heading = AddLabel(header, "Screen", 18);
        heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        AddButton(header, "Close", () => SelectGroup(canvas.SelectedFamilyId));
        AddTextField(inspectorContent, "Title", screen.Title, value => { screen.Title = value; MarkChanged(true); });
        var grouping = new HBoxContainer();
        inspectorContent.AddChild(grouping);
        var group = AddFieldColumn(grouping);
        var section = AddFieldColumn(grouping);
        AddTextField(group, "Group", screen.Group, value => { screen.Group = value; MarkChanged(true); }, "Independent");
        AddTextField(section, "Section", screen.Section, value => { screen.Section = value; MarkChanged(true); }, "Screens");
        groupLinks = new CheckButton { Text = "Show links for this group", ButtonPressed = canvas.FamilyLinksVisible(GroupId(screen)) };
        groupLinks.Toggled += visible => canvas.SetFamilyLinksVisible(GroupId(screen), visible);
        inspectorContent.AddChild(groupLinks);

        inspectorContent.AddChild(new HSeparator());
        var sceneFile = AddLabel(inspectorContent, PathLabel(screen.ScenePath, "Scene missing"));
        sceneFile.TooltipText = screen.ScenePath;
        var sceneActions = new HBoxContainer();
        inspectorContent.AddChild(sceneActions);
        var open = AddButton(sceneActions, "Open Scene", () => OpenScene(screen), "Open the source scene in Godot. Use F6 to run that scene.");
        open.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        open.Disabled = !IsScene(screen.ScenePath);
        AddButton(sceneActions, "Change Scene…", () => ChooseScene(screen), "Choose a new scene for this screen");
        var imageActions = new HBoxContainer();
        inspectorContent.AddChild(imageActions);
        var screenshot = AddButton(imageActions, "Choose PNG…", () => imagePicker.PopupCenteredRatio(0.65f));
        screenshot.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        if (ScreenClipboard.IsAvailable)
        {
            var copy = AddButton(imageActions, "Copy PNG", () => canvas.HandleCopySelectedScreenshot(),
                "Copy the full-size screenshot (⌘C)");
            copy.Disabled = ReadTexture(screen.ImagePath) == null;
        }
        var clear = AddButton(imageActions, "Clear", () => SetScreenshot(screen, ""), "Remove the screenshot from this screen");
        clear.Disabled = string.IsNullOrEmpty(screen.ImagePath);
        var imageFile = AddLabel(inspectorContent, PathLabel(screen.ImagePath, "Screenshot pending"));
        imageFile.TooltipText = screen.ImagePath;

        inspectorContent.AddChild(new HSeparator());
        var routeHeader = new HBoxContainer();
        inspectorContent.AddChild(routeHeader);
        var routes = map.Routes.Where(route => route.From == screen.Id).ToArray();
        var routeHeading = AddLabel(routeHeader, "Transitions", 17);
        routeHeading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        AddButton(routeHeader, "Add…", () => AddRoute(screen), "Add an outgoing transition");
        if (routes.Length == 0)
            AddLabel(inspectorContent, "Add a transition to connect this screen to its destination.");
        else
            BuildRoutes(routes, selectedRoute);

        inspectorContent.AddChild(new HSeparator());
        AddButton(inspectorContent, "Remove Screen…", () => RequestRemoveScreen(screen), "Remove this entry and its transitions from the map");
    }

    private void BuildRoutes(ScreenMapRoute[] routes, ScreenMapRoute selectedRoute)
    {
        var selector = new OptionButton { FitToLongestItem = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (var route in routes) selector.AddItem(RouteCaption(route));
        var selectedIndex = Math.Max(0, Array.IndexOf(routes, selectedRoute));
        selector.Select(selectedIndex);
        inspectorContent.AddChild(selector);
        var detail = new VBoxContainer();
        inspectorContent.AddChild(detail);
        selector.ItemSelected += index => BuildRouteDetail(detail, routes[(int)index], selector, (int)index);
        BuildRouteDetail(detail, routes[selectedIndex], selector, selectedIndex);
    }

    private void BuildRouteDetail(VBoxContainer detail, ScreenMapRoute route, OptionButton selector, int routeIndex)
    {
        ClearChildren(detail);
        var source = selectedScreen;
        AddTextField(detail, "Name", route.Label, value =>
        {
            route.Label = value;
            selector.SetItemText(routeIndex, RouteCaption(route));
            MarkChanged();
        });
        AddLabel(detail, "Destination");
        var destinationPicker = new OptionButton { FitToLongestItem = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var target = map.Screens.First(screen => screen.Id == route.To);
        foreach (var screen in map.Screens)
        {
            var index = destinationPicker.ItemCount;
            destinationPicker.AddItem(DestinationTitle(screen));
            destinationPicker.SetItemMetadata(index, screen.Id);
            if (screen == target) destinationPicker.Select(index);
        }
        detail.AddChild(destinationPicker);
        AddTextField(detail, "Condition", route.Condition, value => { route.Condition = value; MarkChanged(); }, "Optional");
        var effectFields = new HBoxContainer();
        detail.AddChild(effectFields);
        var effectColumn = AddFieldColumn(effectFields);
        var durationColumn = AddFieldColumn(effectFields);
        AddLabel(effectColumn, "Effect");
        var effects = new OptionButton { FitToLongestItem = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (var name in ScreenTransitionPreview.Effects) effects.AddItem(name);
        var effectIndex = Array.IndexOf(ScreenTransitionPreview.Effects, route.Effect);
        if (effectIndex < 0)
        {
            effectIndex = effects.ItemCount;
            effects.AddItem(route.Effect);
        }
        effects.Select(effectIndex);
        effectColumn.AddChild(effects);
        AddLabel(durationColumn, "Duration");
        var duration = new SpinBox
        {
            MinValue = 0, MaxValue = 10, Step = 0.01, Suffix = "s", AllowGreater = true, Value = route.Duration,
            Editable = route.Effect != ScreenTransitionPreview.Instant,
        };
        duration.ValueChanged += value => { route.Duration = (float)value; MarkChanged(); };
        effects.ItemSelected += index =>
        {
            route.Effect = effects.GetItemText((int)index);
            duration.Editable = route.Effect != ScreenTransitionPreview.Instant;
            MarkChanged();
        };
        durationColumn.AddChild(duration);

        var actions = new HBoxContainer();
        detail.AddChild(actions);
        var watch = AddButton(actions, "Preview", () => preview.ShowTransition(
            DisplayTitle(source), DisplayTitle(target), ReadTexture(source.ImagePath), ReadTexture(target.ImagePath), route));
        watch.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        AddButton(actions, "Remove", () =>
        {
            map.Routes.Remove(route);
            MarkChanged(true);
            RefreshInspector();
        }, "Remove this transition from the map");

        void UpdatePreviewAvailability()
        {
            watch.Disabled = ReadTexture(source.ImagePath) == null || ReadTexture(target.ImagePath) == null;
            watch.TooltipText = watch.Disabled ? "Choose a valid PNG for both screens to preview this transition" : "Preview this effect between the two screenshots";
        }
        destinationPicker.ItemSelected += index =>
        {
            route.To = destinationPicker.GetItemMetadata((int)index).AsString();
            target = map.Screens.First(screen => screen.Id == route.To);
            selector.SetItemText(routeIndex, RouteCaption(route));
            MarkChanged(true);
            UpdatePreviewAvailability();
        };
        UpdatePreviewAvailability();
    }

    private string RouteCaption(ScreenMapRoute route)
    {
        var name = string.IsNullOrWhiteSpace(route.Label) ? "Transition" : route.Label.Trim();
        var target = map.Screens.First(screen => screen.Id == route.To);
        return $"{name} → {DestinationTitle(target)}";
    }

    private string DestinationTitle(ScreenMapEntry screen)
    {
        var title = DisplayTitle(screen);
        var sameTitle = map.Screens.Where(entry => DisplayTitle(entry) == title).ToArray();
        if (sameTitle.Length == 1) return title;
        var filename = screen.ScenePath.GetFile();
        var sameFile = sameTitle.Where(entry => entry.ScenePath.GetFile() == filename).ToArray();
        if (sameFile.Length == 1 && filename.Length > 0) return $"{title} · {filename}";
        return $"{title} · State {Array.IndexOf(sameTitle, screen) + 1}";
    }

    private void AddRoute(ScreenMapEntry source)
    {
        var target = map.Screens.FirstOrDefault(screen => screen != source) ?? source;
        var route = new ScreenMapRoute { From = source.Id, To = target.Id, Label = "Transition" };
        map.Routes.Add(route);
        MarkChanged(true);
        RefreshInspector(route);
    }

    private void RequestRemoveScreen(ScreenMapEntry screen) => Confirm(
        "Remove Screen?", $"Remove “{DisplayTitle(screen)}” and all of its transitions from the map?", "Remove Screen", () =>
        {
            map.Routes.RemoveAll(route => route.From == screen.Id || route.To == screen.Id);
            map.Screens.Remove(screen);
            SelectScreen(null);
            MarkChanged(true);
        });

    private void AssignImage(string path)
    {
        if (selectedScreen == null) return;
        if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || ReadTexture(path) == null)
        {
            RefreshStatus("Choose an imported PNG from this project.", true);
            return;
        }
        SetScreenshot(selectedScreen, path);
    }

    private void SetScreenshot(ScreenMapEntry screen, string path)
    {
        screen.ImagePath = path;
        MarkChanged(true);
        RefreshInspector();
    }

    private static void AddTextField(Node parent, string title, string value, Action<string> commit, string placeholder = "")
    {
        AddLabel(parent, title);
        var field = new LineEdit { Text = value, PlaceholderText = placeholder, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        field.TextChanged += text => commit(text);
        parent.AddChild(field);
    }

    private static VBoxContainer AddFieldColumn(Node parent)
    {
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        parent.AddChild(column);
        return column;
    }

    private static string PathLabel(string path, string fallback) => string.IsNullOrEmpty(path) ? fallback : path;

    private static void ClearChildren(Node parent)
    {
        foreach (var child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }
}
#endif
