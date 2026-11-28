#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Quack.ScreenMap;

// Canvas state drives editor presentation and is stored separately from the map.
[Tool]
public partial class OverviewCanvas : Control
{
    public sealed class Card
    {
        public ScreenMapEntry Source;
        public string Title;
        public string VariantTitle;
        public string Group;
        public string FamilyId;
        public string FamilyTitle;
        public Family Family;
        public Texture2D Texture;
        public Rect2 Bounds;
    }

    public sealed class Family
    {
        public string Id;
        public string Title;
        public string Section;
        public int AutoIndex;
        public readonly List<Card> Cards = new();
        public Rect2 Bounds;
        public Rect2 ToggleBounds;
    }

    public sealed class Link
    {
        public Family From;
        public Family To;
        public int RouteCount;
    }

    public readonly List<Card> Cards = new();
    public readonly List<Family> Families = new();
    public readonly List<Link> Links = new();
    public readonly Dictionary<string, Vector2> Sections = new();
    public Action<ScreenMapEntry> CardPressed;
    public Action<ScreenMapEntry> CardDoubleClicked;
    public Action ViewChanged;
    public Action LayoutChanged;
    public Action<string, bool> FamilyVisibilityChanged;
    public Action<bool> ScreenshotCopied;
    public Control CopyShortcutScope { get; set; }
    private ScreenMapEntry selectedSource;
    private string selectedFamilyId = "";
    public ScreenMapEntry SelectedSource
    {
        get => selectedSource;
        set
        {
            selectedSource = value;
            selectedFamilyId = value == null ? "" : Cards.FirstOrDefault(card => card.Source == value)?.FamilyId ?? "";
            QueueRedraw();
        }
    }
    public string SelectedFamilyId => selectedFamilyId;
    public Action<string> GroupPressed;
    public bool ShowLinks { get; private set; }
    public bool OnlySelectedGroup { get; private set; }
    public string FocusHint => ShowLinks && OnlySelectedGroup && selectedFamilyId.Length == 0
        ? "Select a group to see its connections" : "";
    public float Zoom { get; private set; } = 0.85f;
    public Vector2 Pan { get; private set; } = new(32, 40);
    private bool panning;
    private bool spaceHeld;
    private Card pressedCard;
    private Family pressedToggle;
    private Family draggedFamily;
    private bool familyMoved;
    private Vector2 dragOrigin;
    private Vector2 dragGrabOffset;
    private Family[] dragOrder;
    private Vector2 pressPosition;
    private string hoveredTitle = "";
    private Rect2 contentBounds;
    private static readonly Color Accent = new(0.35f, 0.80f, 0.94f);
    private float DisplayZoom => Zoom * EditorInterface.Singleton.GetEditorScale();
    private const float WheelPanDistance = 64;
    private const float TrackpadPanDistance = 24;
    private const float CardWidth = 250;
    private const float StepX = 278;
    private const float RowGap = 30;
    private const float CardPadding = 10;
    private const float PreviewWidth = CardWidth - 2 * CardPadding;
    private const float FamilyHeader = 152;
    private const float FamilyPadding = 16;
    private const float SectionWidth = StepX * 4 + 80;
    private const string VisibilityPath = "user://quack-screen-map-links.cfg";
    private const string LayoutPath = "user://quack-screen-map-layout.cfg";
    private string layoutKey = "";
    private readonly Dictionary<string, Vector2> familyPositions = new();
    private string[] familyOrder = System.Array.Empty<string>();
    public IReadOnlyDictionary<string, Vector2> FamilyPositions => familyPositions;
    public string LayoutKey => layoutKey;
    public new OverviewGraphLayout.Mode LayoutMode { get; private set; } = OverviewGraphLayout.Mode.Connections;
    private OverviewConnections.Connection[] connections = System.Array.Empty<OverviewConnections.Connection>();
    private const float ContactSpacing = 32;
    private bool fitToViewport;
    private bool routesDirty = true;
    private readonly HashSet<string> hiddenFamilyIds = new();
    public IReadOnlyCollection<string> HiddenFamilyIds => hiddenFamilyIds;
    public IEnumerable<Link> VisibleLinks => ShowLinks
        ? Links.Where(link => PairVisible(link.From.Id, link.To.Id))
        : Enumerable.Empty<Link>();
    public IReadOnlyList<OverviewConnections.Connection> Connections { get { EnsureRoutes(); return connections; } }
    public IEnumerable<OverviewConnections.Connection> VisibleConnections => ShowLinks
        ? Connections.Where(connection => PairVisible(connection.A, connection.B))
        : Enumerable.Empty<OverviewConnections.Connection>();

    private bool PairVisible(string a, string b) => FamilyLinksVisible(a) && FamilyLinksVisible(b)
        && (!OnlySelectedGroup || selectedFamilyId == a || selectedFamilyId == b);

    public void SelectFamily(string id)
    {
        selectedFamilyId = Families.Any(family => family.Id == id) ? id : "";
        selectedSource = null;
        QueueRedraw();
    }

    public override void _Ready()
    {
        ClipContents = true;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.All;
        Resized += OnCanvasResized;
        MouseExited += () => { panning = false; pressedCard = null; pressedToggle = null; };
        FocusExited += FinishInteraction;
        GetWindow().FocusExited += FinishInteraction;
        TreeExiting += () => { FinishInteraction(); GetWindow().FocusExited -= FinishInteraction; };
    }

    private void OnCanvasResized()
    {
        QueueRedraw();
        if (fitToViewport) CallDeferred(nameof(RefitAfterResize));
    }

    private void RefitAfterResize()
    {
        if (IsInsideTree() && fitToViewport && draggedFamily == null && Families.Count > 0) Fit();
    }

    public void Arrange()
    {
        if (LayoutMode == OverviewGraphLayout.Mode.Sections) ArrangeSections();
        else
        {
            foreach (var family in Families) SetFamilyGeometry(family, Math.Clamp(family.Cards.Count, 1, 4));
            var positions = OverviewGraphLayout.Calculate(LayoutMode, GraphItems(), GraphEdges());
            foreach (var family in Families) MoveFamily(family, positions[family.Id]);
        }
        foreach (var family in Families)
            if (familyPositions.TryGetValue(family.Id, out var position)) MoveFamily(family, position);
        Families.Sort((a, b) => OrderIndex(a).CompareTo(OrderIndex(b)));
        UpdateContentBounds();
        routesDirty = true;
        QueueRedraw();
        if (fitToViewport) CallDeferred(nameof(RefitAfterResize));
    }

    private OverviewGraphLayout.Item[] GraphItems() => Families.Select(family => new OverviewGraphLayout.Item {
        Id = family.Id, Size = family.Bounds.Size, Order = family.AutoIndex,
    }).ToArray();

    private (string From, string To)[] GraphEdges() => Links.Select(link => (link.From.Id, link.To.Id)).ToArray();

    private static float PreviewTop(Card card) => string.IsNullOrEmpty(card.VariantTitle) ? 12 : 66;

    private static float PreviewHeight(Card card)
    {
        var size = card.Texture?.GetSize() ?? Vector2.Zero;
        return size.X > 0 && size.Y > 0 ? Mathf.Clamp(PreviewWidth * size.Y / size.X, 90, 520) : 130;
    }

    private static void SetFamilyGeometry(Family family, int columns)
    {
        float y = FamilyHeader + FamilyPadding;
        for (var start = 0; start < family.Cards.Count; start += columns)
        {
            float rowHeight = 0;
            for (var column = 0; column < columns && start + column < family.Cards.Count; column++)
            {
                var card = family.Cards[start + column];
                var height = PreviewTop(card) + PreviewHeight(card) + 12;
                card.Bounds = new Rect2(FamilyPadding + column * StepX, y, CardWidth, height);
                rowHeight = Math.Max(rowHeight, height);
            }
            y += rowHeight + RowGap;
        }
        if (family.Cards.Count > 0) y -= RowGap;
        var size = new Vector2(columns * StepX - (StepX - CardWidth) + 2 * FamilyPadding, y + FamilyPadding);
        family.Bounds = new Rect2(Vector2.Zero, size);
        family.ToggleBounds = new Rect2(size.X - 126, 74, 110, 28);
    }

    private void ArrangeSections()
    {
        var groups = Families.OrderBy(family => family.AutoIndex).GroupBy(family => family.Section).ToArray();
        float y = 0;
        for (var row = 0; row * 3 < groups.Length; row++)
        {
            var height = 0f;
            var sectionX = 0f;
            for (var column = 0; column < 3 && row * 3 + column < groups.Length; column++)
            {
                var group = groups[row * 3 + column];
                var origin = new Vector2(sectionX, y);
                var x = 0f;
                var width = 0f;
                var localY = 60f;
                var rowHeight = 0f;
                foreach (var family in group)
                {
                    var columns = Math.Clamp(family.Cards.Count, 1, 4);
                    if (columns == 4 && family.Cards.Count == 4 && x > 0
                        && x + 4 * StepX - (StepX - CardWidth) + 2 * FamilyPadding > SectionWidth
                        && x + 3 * StepX - (StepX - CardWidth) + 2 * FamilyPadding <= SectionWidth)
                        columns = 3;
                    SetFamilyGeometry(family, columns);
                    var size = family.Bounds.Size;
                    if (x > 0 && x + size.X > SectionWidth)
                    {
                        localY += rowHeight + 32;
                        x = 0;
                        rowHeight = 0;
                    }
                    MoveFamily(family, origin + new Vector2(x, localY));
                    width = Math.Max(width, x + size.X);
                    x += size.X + 32;
                    rowHeight = Math.Max(rowHeight, size.Y);
                }
                height = Math.Max(height, localY + rowHeight);
                sectionX += width + 104;
            }
            y += height + 88;
        }
    }

    private int OrderIndex(Family family)
    {
        var index = System.Array.IndexOf(familyOrder, family.Id);
        return index < 0 ? familyOrder.Length + family.AutoIndex : index;
    }

    public void UseLayoutKey(string key, OverviewGraphLayout.Mode defaultMode = OverviewGraphLayout.Mode.Connections)
    {
        FinishInteraction();
        layoutKey = key ?? "";
        LoadLinkVisibility();
        familyPositions.Clear();
        familyOrder = System.Array.Empty<string>();
        var config = new ConfigFile();
        LayoutMode = defaultMode;
        if (FileAccess.FileExists(LayoutPath) && config.Load(LayoutPath) == Error.Ok)
        {
            var value = config.GetValue(layoutKey.Sha256Text(), "layout_mode", (int)defaultMode).AsInt32();
            if (Enum.IsDefined(typeof(OverviewGraphLayout.Mode), value)) LayoutMode = (OverviewGraphLayout.Mode)value;
            LoadModePositions(config);
        }
        routesDirty = true;
        LayoutChanged?.Invoke();
    }

    private void LoadModePositions(ConfigFile config)
    {
        familyPositions.Clear();
        familyOrder = System.Array.Empty<string>();
        var section = layoutKey.Sha256Text() + ":" + (int)LayoutMode;
        if (!config.HasSection(section)) return;
        var positions = config.GetValue(section, "positions", new Godot.Collections.Dictionary());
        if (positions.VariantType == Variant.Type.Dictionary)
        {
            foreach (var (key, value) in positions.AsGodotDictionary())
            {
                if (key.VariantType != Variant.Type.String || value.VariantType != Variant.Type.Vector2) continue;
                var position = value.AsVector2();
                if (float.IsFinite(position.X) && float.IsFinite(position.Y)) familyPositions[key.AsString()] = position;
            }
        }
        familyOrder = config.GetValue(section, "order", System.Array.Empty<string>()).AsStringArray();
    }

    public void SetLayoutMode(OverviewGraphLayout.Mode mode)
    {
        FinishInteraction();
        LayoutMode = mode;
        var config = new ConfigFile();
        if (!FileAccess.FileExists(LayoutPath) || config.Load(LayoutPath) != Error.Ok) config = new ConfigFile();
        LoadModePositions(config);
        Arrange();
        SaveLayout();
        Fit();
        LayoutChanged?.Invoke();
    }

    private void SaveLayout()
    {
        if (layoutKey.Length == 0) return;
        var config = new ConfigFile();
        if (FileAccess.FileExists(LayoutPath) && config.Load(LayoutPath) != Error.Ok) return;
        var schemaSection = layoutKey.Sha256Text();
        config.SetValue(schemaSection, "layout_mode", (int)LayoutMode);
        var section = schemaSection + ":" + (int)LayoutMode;
        var positions = new Godot.Collections.Dictionary();
        foreach (var (id, position) in familyPositions) positions[id] = position;
        config.SetValue(section, "positions", positions);
        familyOrder = Families.Select(family => family.Id).ToArray();
        config.SetValue(section, "order", familyOrder);
        if (config.Save(LayoutPath) != Error.Ok) GD.PushWarning("Could not save the screen map layout.");
    }

    public void ResetLayout()
    {
        EndFamilyDrag(true);
        familyPositions.Clear();
        familyOrder = System.Array.Empty<string>();
        Families.Sort((a, b) => a.AutoIndex.CompareTo(b.AutoIndex));
        SaveLayout();
        Arrange();
        ReadableView();
    }

    private void MoveFamily(Family family, Vector2 position)
    {
        var delta = position - family.Bounds.Position;
        family.Bounds = new Rect2(position, family.Bounds.Size);
        family.ToggleBounds = new Rect2(family.ToggleBounds.Position + delta, family.ToggleBounds.Size);
        foreach (var card in family.Cards) card.Bounds = new Rect2(card.Bounds.Position + delta, card.Bounds.Size);
        routesDirty = true;
    }

    private void UpdateContentBounds()
    {
        Sections.Clear();
        if (Families.Count == 0) { contentBounds = new Rect2(Vector2.Zero, Vector2.One); return; }
        contentBounds = Families[0].Bounds;
        foreach (var family in Families) contentBounds = contentBounds.Merge(family.Bounds);
        foreach (var group in Families.OrderBy(family => family.AutoIndex).GroupBy(family => family.Section))
            Sections[group.Key] = new Vector2(group.Min(family => family.Bounds.Position.X), group.Min(family => family.Bounds.Position.Y) - 60);
    }

    public void FinishInteraction()
    {
        EndFamilyDrag();
        spaceHeld = false;
        panning = false;
        pressedCard = null;
        pressedToggle = null;
    }

    private void EndFamilyDrag(bool cancel = false)
    {
        if (draggedFamily == null) return;
        if (familyMoved)
        {
            if (cancel)
            {
                MoveFamily(draggedFamily, dragOrigin);
                Families.Clear();
                Families.AddRange(dragOrder);
            }
            else { familyPositions[draggedFamily.Id] = draggedFamily.Bounds.Position; SaveLayout(); }
            UpdateContentBounds();
            routesDirty = true;
            QueueRedraw();
        }
        draggedFamily = null;
        familyMoved = false;
        dragOrder = null;
        MouseDefaultCursorShape = CursorShape.Arrow;
        if (fitToViewport) CallDeferred(nameof(RefitAfterResize));
    }

    public void ToggleLinks(bool enabled) { ShowLinks = enabled; QueueRedraw(); }

    public void SetOnlySelectedGroup(bool enabled, bool persist = true)
    {
        OnlySelectedGroup = enabled;
        if (persist) SaveLinkVisibility();
        QueueRedraw();
    }

    public bool FamilyLinksVisible(string id) => !hiddenFamilyIds.Contains(id);

    public void SetFamilyLinksVisible(string id, bool visible, bool persist = true)
    {
        if (visible) hiddenFamilyIds.Remove(id); else hiddenFamilyIds.Add(id);
        if (persist) SaveLinkVisibility();
        FamilyVisibilityChanged?.Invoke(id, visible);
        QueueRedraw();
    }

    private void SaveLinkVisibility()
    {
        if (layoutKey.Length == 0) return;
        var config = new ConfigFile();
        if (FileAccess.FileExists(VisibilityPath) && config.Load(VisibilityPath) != Error.Ok) return;
        var section = layoutKey.Sha256Text();
        config.SetValue(section, "hidden_families", hiddenFamilyIds.Order(StringComparer.Ordinal).ToArray());
        config.SetValue(section, "only_selected_group", OnlySelectedGroup);
        if (config.Save(VisibilityPath) != Error.Ok) GD.PushWarning("Could not save screen map connection visibility.");
    }

    private void LoadLinkVisibility()
    {
        OnlySelectedGroup = false;
        hiddenFamilyIds.Clear();
        if (layoutKey.Length == 0 || !FileAccess.FileExists(VisibilityPath)) return;
        var config = new ConfigFile();
        if (config.Load(VisibilityPath) != Error.Ok) return;
        var section = layoutKey.Sha256Text();
        OnlySelectedGroup = config.GetValue(section, "only_selected_group", false).AsBool();
        foreach (var id in config.GetValue(section, "hidden_families", System.Array.Empty<string>()).AsStringArray())
            hiddenFamilyIds.Add(id);
    }

    public void SetZoom(float zoom, Vector2? anchor = null)
    {
        fitToViewport = false;
        var boundedZoom = Mathf.Clamp(zoom, 0.02f, 1.8f);
        if (boundedZoom == Zoom) return;
        var center = anchor ?? Size / 2;
        var point = (center - Pan) / DisplayZoom;
        Zoom = boundedZoom;
        Pan = center - point * DisplayZoom;
        QueueRedraw();
        ViewChanged?.Invoke();
    }

    public void ReadableView()
    {
        fitToViewport = false;
        var ordered = Families.OrderBy(family => family.AutoIndex).ToArray();
        var focus = ordered.FirstOrDefault(family => family.Id == SelectedFamilyId);
        if (focus == null && LayoutMode == OverviewGraphLayout.Mode.Hub)
        {
            var hub = OverviewGraphLayout.HubId(ordered.Select(family => family.Id), GraphEdges());
            focus = ordered.FirstOrDefault(family => family.Id == hub);
        }
        focus ??= ordered.FirstOrDefault();
        Zoom = 0.85f;
        Pan = new Vector2(32, 40) * EditorInterface.Singleton.GetEditorScale()
            - (focus?.Bounds.Position ?? Vector2.Zero) * DisplayZoom;
        QueueRedraw();
        ViewChanged?.Invoke();
    }

    public void Fit()
    {
        fitToViewport = true;
        UpdateContentBounds();
        if (ShowLinks && draggedFamily == null)
        {
            EnsureRoutes();
            foreach (var point in VisibleConnections.SelectMany(connection => connection.Trunk
                .Concat(connection.AtA.InputBranch).Concat(connection.AtA.OutputBranch)
                .Concat(connection.AtB.InputBranch).Concat(connection.AtB.OutputBranch))) contentBounds = contentBounds.Expand(point);
        }
        var scale = EditorInterface.Singleton.GetEditorScale();
        Zoom = Mathf.Clamp(Math.Min((Size.X - 64 * scale) / contentBounds.Size.X,
                                   (Size.Y - 64 * scale) / contentBounds.Size.Y) / scale, 0.02f, 1.8f);
        Pan = (Size - contentBounds.Size * DisplayZoom) / 2 - contentBounds.Position * DisplayZoom;
        QueueRedraw();
        ViewChanged?.Invoke();
    }

    public void GoToSection(string group)
    {
        if (!Sections.TryGetValue(group, out var origin)) return;
        fitToViewport = false;
        Zoom = 0.85f;
        Pan = new Vector2(32, 40) * EditorInterface.Singleton.GetEditorScale() - origin * DisplayZoom;
        QueueRedraw();
        ViewChanged?.Invoke();
    }

    public void GoToFamily(string id)
    {
        var family = Families.FirstOrDefault(item => item.Id == id);
        if (family == null) return;
        fitToViewport = false;
        Zoom = 0.85f;
        Pan = new Vector2(32, 40) * EditorInterface.Singleton.GetEditorScale() - family.Bounds.Position * DisplayZoom;
        QueueRedraw();
        ViewChanged?.Invoke();
    }

    public Texture2D SelectedSnapshot =>
        SelectedSource == null ? null : Cards.FirstOrDefault(card => card.Source == SelectedSource)?.Texture;

    internal bool HandleCopySelectedScreenshot()
    {
        if (!ScreenClipboard.IsAvailable || SelectedSnapshot is not { } snapshot) return false;
        var copied = ScreenClipboard.CopyPng(snapshot);
        ScreenshotCopied?.Invoke(copied);
        return true;
    }

    public override void _ShortcutInput(InputEvent input)
    {
        if (!IsVisibleInTree() || !ScreenClipboard.IsCopyShortcut(input)) return;
        var viewport = GetViewport();
        var focus = viewport.GuiGetFocusOwner();
        if (focus == null || focus is LineEdit or TextEdit
            || (focus != this && CopyShortcutScope?.IsAncestorOf(focus) != true)) return;
        if (HandleCopySelectedScreenshot()) viewport.SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventKey key && key.Keycode == Key.Space)
        {
            spaceHeld = key.Pressed;
            AcceptEvent();
        }
        if (input is InputEventKey escape && escape.Pressed && escape.Keycode == Key.Escape)
        {
            if (draggedFamily != null) { EndFamilyDrag(true); AcceptEvent(); return; }
            SelectedSource = null;
            CardPressed?.Invoke(null);
            QueueRedraw();
            AcceptEvent();
        }
        if (input is InputEventMouseButton button)
        {
            if (button.Pressed && (button.ButtonIndex == MouseButton.WheelUp || button.ButtonIndex == MouseButton.WheelDown))
            {
                if (draggedFamily != null) { AcceptEvent(); return; }
                if (button.CtrlPressed || button.MetaPressed)
                    SetZoom(OverviewScroll.Zoom(Zoom, OverviewScroll.WheelSteps(button)), button.Position);
                else
                {
                    fitToViewport = false;
                    var delta = OverviewScroll.WheelSteps(button) * WheelPanDistance;
                    Pan += button.ShiftPressed ? new Vector2(delta, 0) : new Vector2(0, delta);
                    QueueRedraw();
                }
                AcceptEvent();
            }
            if (button.ButtonIndex == MouseButton.Middle || button.ButtonIndex == MouseButton.Left && spaceHeld)
            {
                EndFamilyDrag();
                panning = button.Pressed;
                if (panning) { fitToViewport = false; GrabFocus(); }
                AcceptEvent();
            }
            else if (button.ButtonIndex == MouseButton.Left)
            {
                if (!button.Pressed && draggedFamily != null) { EndFamilyDrag(); AcceptEvent(); return; }
                var card = Hit(button.Position);
                var toggle = HitToggle(button.Position);
                if (button.Pressed)
                {
                    GrabFocus();
                    pressedCard = card;
                    pressedToggle = toggle;
                    pressPosition = button.Position;
                    var header = HitHeader(button.Position);
                    if (header != null && toggle == null)
                    {
                        SelectFamily(header.Id);
                        GroupPressed?.Invoke(header.Id);
                        draggedFamily = header;
                        familyMoved = false;
                        dragOrigin = header.Bounds.Position;
                        dragGrabOffset = (button.Position - Pan) / DisplayZoom - dragOrigin;
                        dragOrder = Families.ToArray();
                    }
                    if (button.DoubleClick && card != null) CardDoubleClicked?.Invoke(card.Source);
                }
                else if (toggle != null && toggle == pressedToggle && pressPosition.DistanceTo(button.Position) < 6)
                    SetFamilyLinksVisible(toggle.Id, !FamilyLinksVisible(toggle.Id));
                else if (card != null && card == pressedCard && pressPosition.DistanceTo(button.Position) < 6)
                {
                    SelectedSource = card.Source;
                    CardPressed?.Invoke(card.Source);
                    QueueRedraw();
                }
                if (!button.Pressed) { pressedCard = null; pressedToggle = null; }
                AcceptEvent();
            }
        }
        if (input is InputEventMouseMotion motion)
        {
            var pointer = motion.Position;
            if (draggedFamily != null)
            {
                // Control owns the gesture from press to release. Some macOS
                // synthetic drag motions omit ButtonMask while the capture is active.
                if (familyMoved || pressPosition.DistanceTo(pointer) >= 6)
                {
                    fitToViewport = false;
                    if (!familyMoved) { Families.Remove(draggedFamily); Families.Add(draggedFamily); familyMoved = true; }
                    MoveFamily(draggedFamily, (pointer - Pan) / DisplayZoom - dragGrabOffset);
                    UpdateContentBounds();
                    MouseDefaultCursorShape = CursorShape.Move;
                    QueueRedraw();
                }
                AcceptEvent();
                return;
            }
            if (panning)
            {
                Pan += motion.Relative;
                QueueRedraw();
                AcceptEvent();
            }
            var toggle = HitToggle(pointer);
            var header = HitHeader(pointer);
            MouseDefaultCursorShape = toggle != null ? CursorShape.PointingHand : header != null ? CursorShape.Move : CursorShape.Arrow;
            var title = toggle != null ? $"{(FamilyLinksVisible(toggle.Id) ? "Hide" : "Show")} connections for {toggle.Title}"
                : PortTitle(pointer) ?? (header != null ? $"Select or drag {header.Title}" : Hit(pointer)?.Title ?? "");
            if (title != hoveredTitle) { hoveredTitle = title; TooltipText = title; }
        }
        if (input is InputEventPanGesture gesture)
        {
            if (draggedFamily != null) { AcceptEvent(); return; }
            if (gesture.CtrlPressed || gesture.MetaPressed)
            {
                if (gesture.Delta.Y != 0)
                    SetZoom(OverviewScroll.Zoom(Zoom, -gesture.Delta.Y), gesture.Position);
            }
            else
            {
                fitToViewport = false;
                Pan -= gesture.Delta * TrackpadPanDistance;
                QueueRedraw();
            }
            AcceptEvent();
        }
        if (input is InputEventMagnifyGesture magnify)
        {
            if (draggedFamily != null) { AcceptEvent(); return; }
            SetZoom(Zoom * magnify.Factor, magnify.Position);
            AcceptEvent();
        }
    }

    private Family HitFamily(Vector2 position) => Families.LastOrDefault(family => family.Bounds.HasPoint((position - Pan) / DisplayZoom));
    private Card Hit(Vector2 position) => HitFamily(position)?.Cards.LastOrDefault(card => card.Bounds.HasPoint((position - Pan) / DisplayZoom));
    private Family HitToggle(Vector2 position)
    {
        var family = HitFamily(position);
        return family != null && family.ToggleBounds.HasPoint((position - Pan) / DisplayZoom) ? family : null;
    }
    private Family HitHeader(Vector2 position)
    {
        var family = HitFamily(position);
        return family != null && (position.Y - Pan.Y) / DisplayZoom < family.Bounds.Position.Y + FamilyHeader ? family : null;
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), GetThemeColor("dark_color_2", "Editor"));
        DrawSetTransform(Pan, 0, Vector2.One * DisplayZoom);
        var font = GetThemeDefaultFont();
        var foreground = GetThemeColor("font_color", "Label");
        var visible = VisibleConnections.ToArray();
        if (ShowLinks)
        {
            foreach (var connection in visible.Where(connection => !ConnectionSelected(connection)))
                DrawConnection(connection, new Color(Accent, 0.62f));
            foreach (var connection in visible.Where(ConnectionSelected))
                DrawConnection(connection, Accent);
        }
        foreach (var family in Families)
        {
            DrawRect(family.Bounds, GetThemeColor("base_color", "Editor"));
            DrawRect(family.Bounds, FamilySelected(family) ? Accent : new Color(foreground, 0.28f), false,
                (FamilySelected(family) ? 2 : 1) / DisplayZoom);
            DrawMultilineString(font, family.Bounds.Position + new Vector2(16, 32), family.Title,
                HorizontalAlignment.Left, family.Bounds.Size.X - 32, 22, 2, foreground);
            var count = family.Cards.Count;
            DrawString(font, family.Bounds.Position + new Vector2(16, 94), count == 1 ? "1 screen" : $"{count} screens",
                HorizontalAlignment.Left, -1, 15, foreground);
            var check = new Rect2(family.ToggleBounds.Position + new Vector2(0, 5), new Vector2(18, 18));
            DrawRect(check, foreground, false, 1.2f / DisplayZoom);
            if (FamilyLinksVisible(family.Id))
                DrawPolyline(new[] { check.Position + new Vector2(3, 9), check.Position + new Vector2(7, 13), check.Position + new Vector2(15, 4) }, Accent, 2 / DisplayZoom, true);
            DrawString(font, family.ToggleBounds.Position + new Vector2(26, 21), "Arrows", HorizontalAlignment.Left, -1, 16, foreground);
            DrawPorts(family, visible);
            foreach (var card in family.Cards)
            {
                if (!new Rect2(Vector2.Zero, Size).Intersects(new Rect2(card.Bounds.Position * DisplayZoom + Pan, card.Bounds.Size * DisplayZoom))) continue;
                var selected = card.Source == SelectedSource;
                DrawRect(card.Bounds, GetThemeColor("dark_color_1", "Editor"));
                if (selected) DrawRect(card.Bounds.Grow(3), Accent, false, 3 / DisplayZoom);
                var titlePosition = card.Bounds.Position + new Vector2(10, 24);
                if (!string.IsNullOrEmpty(card.VariantTitle))
                    DrawMultilineString(font, titlePosition, card.VariantTitle, HorizontalAlignment.Left, CardWidth - 20, 18, 2, foreground);
                var imageRect = new Rect2(card.Bounds.Position + new Vector2(CardPadding, PreviewTop(card)),
                    new Vector2(PreviewWidth, card.Bounds.Size.Y - PreviewTop(card) - 12));
                DrawPreview(card.Texture, imageRect, font, foreground);
            }
        }
        if (FocusHint.Length > 0)
        {
            DrawSetTransform(Vector2.Zero, 0, Vector2.One);
            var scale = EditorInterface.Singleton.GetEditorScale();
            var legend = new Rect2(new Vector2(12, Size.Y / scale - 42) * scale,
                new Vector2(Math.Max(1, Math.Min(440 * scale, Size.X - 24 * scale)), 32 * scale));
            DrawRect(legend, GetThemeColor("dark_color_1", "Editor"));
            DrawString(font, legend.Position + new Vector2(10, 23) * scale, FocusHint, HorizontalAlignment.Left,
                legend.Size.X - 20 * scale, (int)(15 * scale), foreground);
        }
    }

    private void DrawPreview(Texture2D texture, Rect2 bounds, Font font, Color foreground)
    {
        var size = texture?.GetSize() ?? Vector2.Zero;
        if (size.X > 0 && size.Y > 0)
        {
            var scale = Math.Min(bounds.Size.X / size.X, bounds.Size.Y / size.Y);
            var previewSize = size * scale;
            DrawTextureRect(texture, new Rect2(bounds.GetCenter() - previewSize / 2, previewSize), false);
            return;
        }

        DrawRect(bounds, GetThemeColor("dark_color_2", "Editor"));
        DrawRect(bounds, new Color(foreground, 0.22f), false, 1 / DisplayZoom);
        DrawString(font, new Vector2(bounds.Position.X, bounds.GetCenter().Y + 5), "No preview",
            HorizontalAlignment.Center, bounds.Size.X, 17, new Color(foreground, 0.72f));
    }

    private bool FamilySelected(Family family) => selectedFamilyId == family.Id;
    private bool ConnectionSelected(OverviewConnections.Connection connection) =>
        selectedFamilyId == connection.A || selectedFamilyId == connection.B;

    private void EnsureRoutes()
    {
        // World-space contacts keep the curves stable while zooming. During a
        // drag, preview only incident pairs and refine them once on release.
        if (!routesDirty) return;
        var updated = OverviewConnections.Build(Families.ToDictionary(family => family.Id, family => family.Bounds),
            GraphEdges(), ContactSpacing, preview: draggedFamily != null);
        if (draggedFamily != null)
        {
            var stable = connections.ToDictionary(connection => (connection.A, connection.B));
            updated = updated.Select(connection => connection.A == draggedFamily.Id || connection.B == draggedFamily.Id
                ? connection : stable.GetValueOrDefault((connection.A, connection.B), connection)).ToArray();
        }
        connections = updated;
        routesDirty = false;
    }

    private float ArrowLength => Mathf.Clamp(14, 10 / DisplayZoom, 24 / DisplayZoom);

    private string PortTitle(Vector2 screenPosition)
    {
        foreach (var connection in VisibleConnections)
        {
            string At(OverviewConnections.Endpoint endpoint, string id, bool incoming, bool outgoing)
            {
                var title = Families.First(family => family.Id == id).Title;
                if (incoming && screenPosition.DistanceTo(endpoint.Input * DisplayZoom + Pan) < 8)
                    return $"Incoming · {title}";
                if (outgoing && screenPosition.DistanceTo(endpoint.Output * DisplayZoom + Pan) < 8)
                    return $"Outgoing · {title}";
                return null;
            }
            var title = At(connection.AtA, connection.A, connection.BToA, connection.AToB)
                ?? At(connection.AtB, connection.B, connection.AToB, connection.BToA);
            if (title != null) return title;
        }
        return null;
    }

    private void DrawPorts(Family family, OverviewConnections.Connection[] visible)
    {
        var radius = Math.Min(3.2f / DisplayZoom, ContactSpacing * 0.20f);
        foreach (var connection in visible.Where(connection => connection.A == family.Id || connection.B == family.Id))
        {
            var atA = connection.A == family.Id;
            var endpoint = atA ? connection.AtA : connection.AtB;
            if (atA ? connection.BToA : connection.AToB)
            {
                DrawCircle(endpoint.Input, radius, GetThemeColor("dark_color_2", "Editor"));
                DrawArc(endpoint.Input, radius, 0, Mathf.Tau, 16, Accent, 1.2f / DisplayZoom, true);
            }
            if (atA ? connection.AToB : connection.BToA) DrawCircle(endpoint.Output, radius, Accent);
        }
    }

    private void DrawConnection(OverviewConnections.Connection connection, Color color)
    {
        var thickness = (ConnectionSelected(connection) ? 2.6f : 2f) / DisplayZoom;
        void Stroke(Vector2[] points)
        {
            if (points.Length > 1) DrawPolyline(points, color, thickness, true);
        }
        // Both directions use this single central stroke. Only their short
        // branches differ, keeping incoming and outgoing contacts separate.
        Stroke(connection.Trunk);
        if (connection.AToB)
        {
            Stroke(connection.AtA.OutputBranch);
            Stroke(connection.AtB.InputBranch);
            DrawArrow(connection.AtB.InputBranch, color);
        }
        if (connection.BToA)
        {
            Stroke(connection.AtB.OutputBranch);
            Stroke(connection.AtA.InputBranch);
            DrawArrow(connection.AtA.InputBranch, color);
        }
    }

    private void DrawArrow(Vector2[] points, Color color)
    {
        if (points.Length < 2) return;
        var end = points[^1];
        var previous = points.Reverse().Skip(1).FirstOrDefault(point => point.DistanceSquaredTo(end) > 0.0001f, end);
        var direction = (end - previous).Normalized();
        if (direction.LengthSquared() < 0.5f) return;
        var normal = new Vector2(-direction.Y, direction.X);
        var length = ArrowLength;
        DrawColoredPolygon(new[] { end, end - direction * length - normal * length * 0.40f,
            end - direction * length + normal * length * 0.40f }, color);
    }
}

internal static class OverviewScroll
{
    // Godot converts macOS wheel steps to a factor of 0.3.
    private static readonly float WheelFactorPerStep = OperatingSystem.IsMacOS() ? 0.3f : 1.0f;

    public static float WheelSteps(InputEventMouseButton button)
    {
        var steps = button.Factor > 0 ? button.Factor / WheelFactorPerStep : 1.0f;
        return button.ButtonIndex == MouseButton.WheelUp ? steps : -steps;
    }

    // Multiplication preserves the total zoom when Mos splits one step into multiple events.
    public static float Zoom(float zoom, float steps) => zoom * Mathf.Exp(0.055f * steps);
}
#endif
