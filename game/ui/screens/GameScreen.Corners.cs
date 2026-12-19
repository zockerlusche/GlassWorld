using GlassWorld.Contracts;
using GlassWorld.Game.Ui.Components;
using GlassWorld.Presentation.Ui;
using GlassWorld.Presentation.World;
using Godot;

namespace GlassWorld.Game.Ui.Screens;

/// <summary>
/// The corners of Variante A (A1682, D957 v4 section 1 and step 1, B2643), the standard layout: top left a round
/// portrait per inhabitant with name and what it does; top right the time block (speeds as symbols, season, date,
/// time, weather, the favour bar) with five round buttons (menu, questions, mail, chronicle, inhabitants); below
/// it on the right the one place for the window a button opens or the card; the log at the bottom left; the
/// middle stays free. The old layout stays as a fallback until step 3 (TL #23224).
/// </summary>
public partial class GameScreen
{
    private readonly PanelContainer _corner = new() { Name = "Corner", Visible = false, ThemeTypeVariation = UiTheme.WorldPanel };
    private readonly HBoxContainer _cornerSpeed = new() { Name = "Speeds" };
    private readonly HBoxContainer _cornerDate = new() { Name = "Date" };
    private readonly HBoxContainer _cornerFavor = new() { Name = "Favor" };
    private readonly HBoxContainer _cornerButtons = new() { Name = "Buttons", Alignment = BoxContainer.AlignmentMode.End };
    private readonly GwIcon _seasonIcon = new() { Name = "Season", MouseFilter = Control.MouseFilterEnum.Stop, TooltipAutoTranslateMode = Node.AutoTranslateModeEnum.Disabled };
    // A1800 (Marcel D1192 #19): the air temperature beside the time; right-aligned in its steady width.
    private readonly Label _air = new() { Name = "Air", HorizontalAlignment = HorizontalAlignment.Right, MouseFilter = Control.MouseFilterEnum.Stop, AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled, TooltipText = "ui.clock.air_tooltip", TooltipAutoTranslateMode = Node.AutoTranslateModeEnum.Always };
    private readonly GwIcon _weatherIcon = new() { Name = "Weather", MouseFilter = Control.MouseFilterEnum.Stop, TooltipAutoTranslateMode = Node.AutoTranslateModeEnum.Disabled };
    private readonly ProgressBar _favorBar = new() { Name = "FavorBar", ShowPercentage = false, MouseFilter = Control.MouseFilterEnum.Stop, TooltipText = "ui.favor.tooltip", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
    // A1800 (B2839): how far the season has come, as a short bar after its name ('day x of y' in the tooltip).
    private readonly ProgressBar _seasonBar = new() { Name = "SeasonBar", ShowPercentage = false, MinValue = 0, MouseFilter = Control.MouseFilterEnum.Stop, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, TooltipAutoTranslateMode = Node.AutoTranslateModeEnum.Disabled };
    private readonly GwIcon _favorThumb = new() { Name = "FavorThumb", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
    private readonly GwRoundButton _menuRound = new() { Name = "CornerMenu" };
    private readonly GwPortraitList _portraits = new() { Visible = false };
    private readonly Dictionary<string, Texture2D> _portraitPictures = new(StringComparer.Ordinal);
    private readonly Queue<string> _portraitWanted = new();
    private readonly HashSet<string> _portraitAsked = new(StringComparer.Ordinal);
    private HFlowContainer? _topRow;
    private Vector2? _cornerArea;

    // A1752 (B2792): who had an aha lately (invented, built, a new word) - until the portrait is clicked or a game day passed.
    private AhaMarks? _aha;

    // Screenshot runs only: states laid onto the corner, so one picture shows each of them (a new world has only questions).
    private Dictionary<string, PortraitState>? _shotStates;
    private bool _portraitBusy;
    private int _portraitRound;
    private double _portraitScale;

    /// <summary>
    /// Screenshot runs only (A1752): the first inhabitants show knock, worry, aha, question and none, in that order;
    /// <c>false</c> gives the corner back to the world.
    /// </summary>
    public void PortraitStatesForShots(bool on)
    {
        _shotStates = null;
        if (on && _feed is not null)
        {
            PortraitState[] order = [PortraitState.Knock, PortraitState.Worry, PortraitState.Aha, PortraitState.Question, PortraitState.None];
            _shotStates = _feed.Snapshot.Inhabitants.Select(i => i.Id).Order(StringComparer.Ordinal).Take(order.Length)
                .Select((id, n) => (id, n)).ToDictionary(p => p.id, p => order[p.n], StringComparer.Ordinal);
        }
    }

    /// <summary>The portrait list top left (for the UI tour).</summary>
    public GwPortraitList PortraitsForShots => _portraits;

    /// <summary>Builds the corners once (Setup): the round buttons in place of the theme buttons, the time block, the portraits.</summary>
    private void BuildCorners()
    {
        var px = _style!.Tokens.Zones.RoundButtonPx;
        // S1b (D795, TL #25715): the whole time block stands on the world on its soft dark ground, no beige box; the speed
        // and round buttons keep their own form, date, weather and favour take the world's light text.
        var column = new VBoxContainer { Name = "Column" };
        column.AddThemeConstantOverride("separation", _style.Tokens.Window.Gap / 2);
        column.AddChild(TimeBox(_cornerSpeed, _cornerDate));
        column.AddChild(_cornerFavor);
        column.AddChild(_cornerButtons);
        _corner.AddChild(column);
        _cornerSpeed.Alignment = BoxContainer.AlignmentMode.End;
        _cornerDate.Alignment = BoxContainer.AlignmentMode.End;
        _cornerFavor.Alignment = BoxContainer.AlignmentMode.End;

        // Menu first: on, save, load, settings, help and gifts, main menu, quit (TL #23224: help and gifts move into it).
        _menuRound.Setup(UiIconChoiceIcon.Menu, "ui.top.menu_tooltip", px);
        _menuRound.Pressed += () => PauseRequested?.Invoke();
        _cornerButtons.AddChild(_menuRound);

        var icon = new Vector2(px * 0.6f, px * 0.6f);
        _seasonIcon.CustomMinimumSize = icon;
        _weatherIcon.CustomMinimumSize = icon;
        _favorBar.CustomMinimumSize = new Vector2(_style.Tokens.Zones.FavorBarWidth, px * 0.3f);
        _seasonBar.CustomMinimumSize = new Vector2(_style.Tokens.Zones.SeasonBarWidth, px * 0.2f);
        _favorThumb.CustomMinimumSize = icon;

        _root.AddChild(_corner);
        _corner.MinimumSizeChanged += KeepCornerRight;
        _root.AddChild(_portraits);
        _portraits.Setup(_style);
        _portraits.Chosen += id =>
        {
            // A1752: a click on the portrait is the player having seen the aha.
            _aha?.Seen(id);
            Encounter(id);
            _presenter?.ChooseFigure(id);
        };
        _portraits.PictureWanted += WantPortrait;
        _portraits.MoreChosen += () => _sideBar.Open("inhabitants");
        _portraits.PictureOf = id => _portraitPictures.GetValueOrDefault(id);
    }

    /// <summary>
    /// Moves date, time, speeds and favour between the top bar of the old layout and the time block of the corners,
    /// so there is one of each (keys, pause menu and the night find the same buttons in both layouts).
    /// </summary>
    private void MoveClockParts(bool corners)
    {
        if (_topBar is null || _date is null || _day is null || _time is null || _favor is null)
        {
            return;
        }

        _topRow ??= (HFlowContainer)_topBar.GetChild(0);
        if (corners)
        {
            Move(_seasonIcon, _cornerDate, 0);
            Move(_date, _cornerDate, 1);
            Move(_seasonBar, _cornerDate, 2);
            Move(_day, _cornerDate, 3);
            Move(_time, _cornerDate, 4);
            Move(_air, _cornerDate, 5);
            Move(_weatherIcon, _cornerDate, 6);
            for (var i = 0; i < _timeButtons.Count; i++)
            {
                Move(_timeButtons[i].Button, _cornerSpeed, i);
            }

            // The favour as word, bar and thumb (bar rule B2642, TL #25508): the number only in the tooltip.
            Move(_favor, _cornerFavor, 0);
            Move(_favorBar, _cornerFavor, 1);
            Move(_favorThumb, _cornerFavor, 2);
            return;
        }

        // The old order: date, day, time, speeds, favour, menu (the corner's symbols wait outside the tree).
        Move(_date, _topRow, 0);
        Move(_day, _topRow, 1);
        Move(_time, _topRow, 2);
        for (var i = 0; i < _timeButtons.Count; i++)
        {
            Move(_timeButtons[i].Button, _topRow, 3 + i);
        }

        Move(_favor, _topRow, 3 + _timeButtons.Count);
        Move(_seasonIcon, _cornerDate, 0);
        Move(_seasonBar, _cornerDate, 1);
        Move(_air, _cornerDate, 2);
        Move(_weatherIcon, _cornerDate, 3);
        Move(_favorBar, _cornerFavor, 0);
        Move(_favorThumb, _cornerFavor, 1);
    }

    /// <summary>
    /// A1762 (Marcel W2183): the time block changes its size between two layouts (another date, a longer season name, a
    /// larger text). A container only grows to the right and never shrinks by itself, so the block stood out of the
    /// picture and jumped back at the next layout. It keeps its right edge at the safe margin instead, at once; a new
    /// height moves the windows below it, so that asks for a full layout in the next frame.
    /// </summary>
    private void KeepCornerRight()
    {
        if (_style is null || _cornerArea is not { } area || !_corner.IsInsideTree())
        {
            return;
        }

        var height = _corner.Size.Y;
        _corner.Size = _corner.GetCombinedMinimumSize();
        _corner.Position = new Vector2(area.X - _style.Tokens.Window.SafeMargin - _corner.Size.X, _corner.Position.Y);
        if (Math.Abs(_corner.Size.Y - height) > 0.5f)
        {
            _relayoutFrames = Math.Max(_relayoutFrames, 1);
        }
    }

    /// <summary>
    /// Self-check (A1762): every digit in turn in the time, the date and the day (as the clock and fast days show them);
    /// the time block must end at the safe margin each time and keep its width. Empty if it does; the clock is shown
    /// again afterwards.
    /// </summary>
    private async Task<string> SteadyCornerProblem(Vector2 view)
    {
        if (_style is null || _time is null || _date is null || _day is null)
        {
            return "the clock is not set up";
        }

        var edge = view.X - _style.Tokens.Window.SafeMargin;
        var labels = new[] { _time, _date, _day, _air };
        var shown = labels.Select(l => l.Text).ToArray();
        float? width = null;
        _clockHeld = true;
        try
        {
            foreach (var digit in "0123456789")
            {
                for (var i = 0; i < labels.Length; i++)
                {
                    labels[i].Text = new string([.. shown[i].Select(c => char.IsAsciiDigit(c) ? digit : c)]);
                    UiFit.SteadyDigits(labels[i], labels[i] == _air ? AirWidest() : null);
                }

                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var end = _corner.Position.X + _corner.Size.X;
                if (Math.Abs(end - edge) > 0.5f)
                {
                    return $"the time block ends at {end:0} with the clock at '{_time.Text}', not at the safe margin {edge:0}";
                }

                width ??= _corner.Size.X;
                if (Math.Abs(_corner.Size.X - width.Value) > 0.5f)
                {
                    return $"the time block is {_corner.Size.X:0} wide with the clock at '{_time.Text}', {width:0} before: it jitters";
                }
            }
        }
        finally
        {
            _clockHeld = false;
            for (var i = 0; i < labels.Length; i++)
            {
                labels[i].Text = shown[i];
                UiFit.SteadyDigits(labels[i], labels[i] == _air ? AirWidest() : null);
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Self-check (TL #26917, Marcel's photo of a window about 1900 px wide): the corners laid out for windows from 1280 to
    /// 1920 pixels wide (the picture's logical size for each, as the game scales it); the time block must end at the safe
    /// margin, stay steady and stay inside each time. Empty if it does; the corners are laid out for the real picture again.
    /// </summary>
    private async Task<string> WindowSizesProblem()
    {
        if (_style is null)
        {
            return "screen not set up";
        }

        var margin = _style.Tokens.Window.SafeMargin;
        try
        {
            foreach (var (width, height) in new[] { (1280, 720), (1366, 768), (1600, 900), (1900, 1000), (1920, 1080) })
            {
                var (w, h) = UiScaling.LogicalSize(width, height, _style.Tokens, _style.ContentScaleFactor);
                var area = new Vector2((float)w, (float)h);
                LayoutCorners(area, margin, _style.Tokens.Window.Gap);
                if (_corner.Position.X < margin - 0.5f)
                {
                    return $"window {width}x{height}: the time block {_corner.Position}+{_corner.Size} does not fit in {area}";
                }

                var steady = await SteadyCornerProblem(area);
                if (steady.Length > 0)
                {
                    return $"window {width}x{height}: {steady}";
                }
            }
        }
        finally
        {
            Layout();
        }

        return string.Empty;
    }

    /// <summary>The temperature as the player reads it ('12 °C').</summary>
    private string AirText(int degrees) =>
        TextFill.Fill(Tr("ui.clock.air"), new Dictionary<string, string> { ["temp"] = degrees.ToString(System.Globalization.CultureInfo.InvariantCulture) });

    /// <summary>The widest temperature text (a sign and two digits): its room stays when the number has fewer.</summary>
    private string AirWidest() => AirText(-88);

    /// <summary>The upper part of the time block (S1b): speeds over date, time and weather, at the right.</summary>
    private static VBoxContainer TimeBox(Control speeds, Control date)
    {
        var rows = new VBoxContainer { Name = "TimeBox", SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd };
        rows.AddChild(speeds);
        rows.AddChild(date);
        return rows;
    }

    /// <summary>
    /// The parts that stand on the world without a box take its theme (S1b, D795): the portraits, the log (corner
    /// layout only) and the favour row. Again after a style change, which builds a new theme.
    /// </summary>
    private void ApplyWorldTheme()
    {
        if (_worldTheme is null)
        {
            return;
        }

        _portraits.Theme = _worldTheme;
        _cornerFavor.Theme = _worldTheme;
        _cornerDate.Theme = _worldTheme;
        var log = _sideBar.PanelOf(ScreenZones.Pinned);
        log.ThemeTypeVariation = _zones ? UiTheme.WorldPanel : UiTheme.WindowPanel;
        log.Theme = _zones ? _worldTheme : null;

        // A1736 (TL #26282): the card and every window a button opens stand on the same dark ground as the corners.
        foreach (var panel in _sideBar.Panels.Where(p => p != log))
        {
            panel.ThemeTypeVariation = _zones ? UiTheme.WorldPanel : UiTheme.WindowPanel;
            panel.Theme = _zones ? _windowTheme : null;
        }

        // The log stands pinned in its corner: nothing to close there (its 'x' is for the side window of the old layout).
        log.CloseButton.Visible = !_zones;
    }

    private static void Move(Control part, Node to, int index)
    {
        if (part.GetParent() != to)
        {
            if (part.GetParent() is { } from)
            {
                from.RemoveChild(part);
            }

            to.AddChild(part);
        }

        to.MoveChild(part, Math.Min(index, to.GetChildCount() - 1));
    }

    /// <summary>The corners from the snapshot (Refresh): portraits, season and weather, favour bar, counts on the buttons.</summary>
    /// <summary>Who knocks on the glass now: the senders of the open messages (B2749).</summary>
    private HashSet<string> Knocking() =>
        _presenter?.Host is { } host
            ? [.. host.Mailbox.Open.Select(m => m.InhabitantId).OfType<string>()]
            : [];

    /// <summary>The inhabitants window with the player's search and filter (B2749); sorting stays with the columns.</summary>
    private void FillInhabitantList()
    {
        if (_style is null || _activities is null)
        {
            return;
        }

        var filter = (InhabitantFilter)Math.Max(0, _inhabitantFilter.GetSelectedId());
        var rows = InhabitantListModel.Filter(_inhabitantRows, _inhabitantSearch.Text, filter, Knocking(), _style.Tokens.Bars, ListName);
        var pinned = Tr("ui.inhabitants.column.pinned");
        _inhabitants.SetRows([.. rows.Where(r => _activities.ContainsKey(r.Id)).Select(r => new GwRow(
            r.Id,
            [pinned, ListName(r), _activities[r.Id], Number(r.WillToLivePercent), Number(r.OpenQuestions)],
            [r.Favourite ? 1 : 0, r.Number, 0, r.WillToLivePercent, r.OpenQuestions]))]);
    }

    private void RefreshCorners(IReadOnlyList<InhabitantRow> rows, ClockView clock)
    {
        if (!_zones || _style is null || _feed is null || _activities is null)
        {
            return;
        }

        var unnamed = Tr("ui.inhabitant.unnamed");
        var zones = _style.Tokens.Zones;
        _portraits.Selected = _cardId;

        // B2749 (TL #25515): from portraits_important_from on only the important ones, and '+N' for the rest.
        // A1752 (B2792): each portrait shows its one state, and the states rank the corner: knock > worry > aha > question > favourites.
        var knocking = Knocking();
        var states = _style.Tokens.PortraitStates;
        var tick = _feed.Snapshot.Time.Tick;
        PortraitState StateOf(InhabitantRow r) => _shotStates?.TryGetValue(r.Id, out var shot) == true
            ? shot
            : CornerModel.State(r, knocking.Contains(r.Id), _aha?.Shows(r.Id, tick) == true, states);
        var (shown, more) = CornerModel.Shown(rows, zones, _cardId, StateOf);
        _portraits.SetRows([.. shown.Select(r => new PortraitEntry(r.Id, ScreenModel.DisplayName(r, unnamed), _activities[r.Id], StateOf(r)))], more);

        var season = CornerModel.SeasonId(clock.SeasonKey);
        _seasonIcon.Icon = CornerModel.IconFor(zones.SeasonIcons, season);
        _seasonIcon.TooltipText = Tr(clock.SeasonKey);
        // A1800 (B2839): the season's progress as a bar; its tooltip is the date's ('day x of y', the lengths).
        _seasonBar.MaxValue = Math.Max(1, clock.DaysPerSeason);
        _seasonBar.Value = Math.Clamp(clock.Day, 0, clock.DaysPerSeason);
        _seasonBar.TooltipText = _date?.TooltipText ?? string.Empty;

        // A1800: the air temperature of the island now; hidden without a weather system.
        _air.Visible = clock.AirC is not null;
        if (clock.AirC is { } air && !_clockHeld)
        {
            _air.Text = AirText(air);
            UiFit.SteadyDigits(_air, AirWidest());
        }

        var weather = _feed.Snapshot.Weather?.Weather;
        _weatherIcon.Visible = weather is not null;
        if (weather is not null)
        {
            _weatherIcon.Icon = CornerModel.IconFor(zones.WeatherIcons, weather);
            _weatherIcon.TooltipText = TextFill.Fill(Tr("ui.corner.weather"), new Dictionary<string, string> { ["weather"] = Tr(VocabKeys.Weather(weather)) });
        }

        var (value, max) = _feed.Favor();
        _favorBar.MaxValue = Math.Max(1, max);
        _favorBar.Value = value;
        var look = CardModel.Judge(BarKind.State, (int)Math.Floor(100 * value / Math.Max(1, max)), _style.Tokens.Bars);
        _favorBar.ThemeTypeVariation = look == BarLook.Bad ? UiTheme.BadBar : string.Empty;
        _favorThumb.Icon = look == BarLook.Bad ? UiIconChoiceIcon.Thumb_down : UiIconChoiceIcon.Thumb_up;
        _favorThumb.Tint = UiTheme.ToGodot(_style.Color(look == BarLook.Bad ? UiColorId.Attention : UiColorId.Positive));
        _favorThumb.Modulate = look == BarLook.Calm ? Colors.Transparent : Colors.White;
        var tip = TextFill.Fill(Tr("ui.favor.bar_tooltip"), new Dictionary<string, string> { ["value"] = Number((long)Math.Floor(value)), ["max"] = Number((long)max) });
        _favorBar.TooltipText = tip;
        _favorBar.TooltipAutoTranslateMode = Node.AutoTranslateModeEnum.Disabled;
        _favor!.TooltipText = tip;
        _favor.TooltipAutoTranslateMode = Node.AutoTranslateModeEnum.Disabled;

        foreach (var (id, button) in _themeButtons)
        {
            if (button is GwRoundButton round)
            {
                round.Count = id switch
                {
                    "questions" => CornerModel.Badge(_feed.Questions().Count),
                    "mailbox" => CornerModel.Badge(_feed.Mail(0).Open.Count),
                    _ => string.Empty,
                };
            }
        }
    }

    /// <summary>A row in view has no still picture: render one, one figure at a time (none headless).</summary>
    private void WantPortrait(string id)
    {
        if (DisplayServer.GetName() == "headless" || !_portraitAsked.Add(id))
        {
            return;
        }

        _portraitWanted.Enqueue(id);
        if (!_portraitBusy)
        {
            _ = RenderPortraitsAsync();
        }
    }

    /// <summary>
    /// The still portraits (D957 v4 step 1, TL #23224: a still first, live in step 6): a fresh copy of the figure in
    /// its own small world, a camera on head and shoulders, rendered once into a picture; then the copy is gone.
    /// </summary>
    private async Task RenderPortraitsAsync()
    {
        _portraitBusy = true;
        try
        {
            while (_portraitWanted.TryDequeue(out var id))
            {
                if (!IsInstanceValid(_presenter) || _presenter?.PortraitFigure(id) is not { } figure || _style is null)
                {
                    continue;
                }

                var round = _portraitRound;

                var px = (int)Math.Ceiling(_style.Tokens.Zones.PortraitPx * 2 * (float)_style.ContentScaleFactor);
                var studio = new SubViewport
                {
                    Name = "PortraitStudio",
                    OwnWorld3D = true,
                    TransparentBg = true,
                    Size = new Vector2I(px, px),
                    RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
                };
                var camera = new Camera3D { Fov = 30, Current = true };
                studio.AddChild(figure);
                studio.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, 20, 0), LightEnergy = 1.1f });
                studio.AddChild(new WorldEnvironment { Environment = new Godot.Environment { AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 0.6f } });
                studio.AddChild(camera);
                AddChild(studio);

                // The idle pose settles in a few frames; then the camera finds the head bone.
                if (!await StudioFramesAsync(studio, round, 4))
                {
                    if (!IsInstanceValid(this))
                    {
                        return;
                    }

                    continue;
                }

                var head = new Vector3(0, 1.6f, 0);
                var skeleton = figure.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().FirstOrDefault();
                var bone = skeleton?.FindBone("DEF-head") ?? -1;
                if (skeleton is not null && bone >= 0)
                {
                    head = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(bone).Origin;
                }

                // Head and shoulders from the front (figures face +z, as in the look prototype's close-ups).
                var look = head + new Vector3(0, -0.02f, 0);
                camera.Position = look + new Vector3(0, 0.04f, 1.05f);
                camera.LookAt(look, Vector3.Up);
                if (!await StudioFramesAsync(studio, round, 3))
                {
                    if (!IsInstanceValid(this))
                    {
                        return;
                    }

                    continue;
                }

                var image = studio.GetTexture().GetImage();
                studio.QueueFree();
                if (image is null || image.IsEmpty())
                {
                    continue;
                }

                _portraitPictures[id] = ImageTexture.CreateFromImage(image);
                _portraits.Redraw();
            }
        }
        finally
        {
            if (IsInstanceValid(this))
            {
                _portraitBusy = false;
            }
        }
    }

    /// <summary>
    /// Waits a few frames for the portrait studio (review GW3 #25496). False when the screen or the studio is gone
    /// meanwhile (main menu, loading) or the pictures were reset (new world, new UI size); then the studio is freed
    /// and its picture is not kept.
    /// </summary>
    private async Task<bool> StudioFramesAsync(SubViewport studio, int round, int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            if (!IsInstanceValid(this) || !IsInsideTree() || !IsInstanceValid(studio) || round != _portraitRound)
            {
                break;
            }

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (IsInstanceValid(this) && IsInsideTree() && IsInstanceValid(studio) && round == _portraitRound)
        {
            return true;
        }

        if (IsInstanceValid(studio))
        {
            studio.QueueFree();
        }

        return false;
    }

    /// <summary>
    /// Forgets all still portraits (a new world, or a new UI size: review GW3 #25496, a picture rendered at 100 %
    /// would be blurry at 150 %). A render under way is dropped; the rows in view ask again.
    /// </summary>
    private void ResetPortraits(double scale)
    {
        _portraitScale = scale;
        _portraitRound++;
        _portraitWanted.Clear();
        _portraitAsked.Clear();
        _portraitPictures.Clear();
        _portraits.Redraw();
    }

    /// <summary>
    /// The corners' layout (position and size only, trap f of GW3 #25014): time block top right, portraits top
    /// left, the open window (or card) on the right below the time block, the log bottom left. Nothing reaches
    /// into the rectangle in the middle (data: zones.middle_share).
    /// </summary>
    private void LayoutCorners(Vector2 area, float margin, float gap)
    {
        _cornerArea = area;
        var log = _sideBar.PanelOf(ScreenZones.Pinned);
        var list = _sideBar.PanelOf("inhabitants");
        var card = _sideBar.PanelOf(ScreenZones.Card);
        PlaceCorners(area, _style!, _corner, _portraits, log, [.. _sideBar.Panels.Where(p => p != log).Select(p => (p, p == list ? _inhabitants.WantedWidth : 0f, p == card))]);
        PlaceToasts();
        FitCard(area);
    }

    /// <summary>
    /// Places the corners (the game and the layout check use the same rule): time block top right, portraits top
    /// left, the windows on the right below the time block, the log bottom left below the portraits. The left parts
    /// stay left of the free middle and the right ones right of it (data: zones.middle_share).
    /// </summary>
    /// <param name="area">The screen (logical pixels).</param>
    /// <param name="style">The UI style.</param>
    /// <param name="corner">The time block.</param>
    /// <param name="portraits">The portrait list.</param>
    /// <param name="log">The log.</param>
    /// <param name="windows">The windows of the right-hand place, with the width their content asks for (0 = none) and whether it is the inhabitant card (wider, data: zones.card_width).</param>
    public static void PlaceCorners(Vector2 area, UiStyle style, Control corner, GwPortraitList portraits, GwSidePanel log, IReadOnlyList<(GwSidePanel Panel, float ContentPx, bool Card)> windows)
    {
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(corner);
        ArgumentNullException.ThrowIfNull(portraits);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(windows);
        var zones = style.Tokens.Zones;
        var margin = style.Tokens.Window.SafeMargin;
        var gap = style.Tokens.Window.Gap;
        var (midX, _, midW, _) = CornerModel.Middle(area.X, area.Y, zones.MiddleShare);
        var leftRoom = (float)midX - margin - gap;
        var rightRoom = area.X - (float)(midX + midW) - margin - gap;

        // A container never shrinks by itself (trap a of GW3 #25014): it takes its minimum before it is placed.
        corner.Size = corner.GetCombinedMinimumSize();
        corner.Position = new Vector2(area.X - margin - corner.Size.X, margin);
        var below = margin + corner.Size.Y + gap;

        // A3138 (D4537): at large sizes the time block reaches far to the left - the portraits keep beside it (only the
        // portraits, no names, when the names do not fit), and below it when not even they fit.
        var room = Math.Min(leftRoom, corner.Position.X - gap - margin);
        portraits.FitRoom(room);
        var listTop = portraits.WantedWidth <= room ? margin : below;
        if (listTop > margin)
        {
            portraits.FitRoom(leftRoom);
            room = leftRoom;
        }

        var frame = portraits.GetThemeStylebox("panel") is { } box ? box.GetContentMargin(Side.Top) + box.GetContentMargin(Side.Bottom) : 0;
        var listHeight = Math.Min(portraits.ContentHeight + frame, (area.Y - listTop - margin) * (float)zones.PortraitListHeightShare);
        portraits.Size = new Vector2(Math.Min(portraits.WantedWidth, room), listHeight);
        portraits.Position = new Vector2(margin, listTop);

        // The log at the bottom left, below the portraits (it gets its own corner shape in step 3).
        var logTop = Math.Max(listTop + listHeight + gap, area.Y - margin - ((area.Y - (2 * margin)) * (float)zones.LogHeightShare));
        // A1684: a few lines on the bottom edge; opened it grows upwards, at most to its share of the height.
        log.Dock(area, style, 0, logTop, left: true, widthPx: zones.LogWidth, maxWidth: leftRoom, fitContent: true, fromBottom: true);

        // A3138: with both sizes large the middle cannot stay free (zones.middle_free_max_scale) - the windows on the right
        // may then reach into it so that their text is whole, but not past the log at the left.
        var windowRoom = CornerModel.MiddleFree(style.Settings.UiScale, style.Settings.TextScale, zones)
            ? rightRoom
            : Math.Max(rightRoom, Math.Min(rightRoom + (float)midW, area.X - margin - gap - (log.Position.X + log.Size.X)));
        foreach (var (panel, contentPx, card) in windows)
        {
            // The card grows with the text size as the portrait list does (D1060 find 7), never past the room on the right.
            var width = card ? (float)(zones.CardWidth * Math.Max(1, style.Settings.TextScale)) : zones.SidePanelWidth;
            panel.Dock(area, style, 0, below, widthPx: width, contentPx: contentPx, maxWidth: windowRoom, fitContent: true);
        }
    }

    /// <summary>
    /// Layout check only: a time block as the corners build it - the speeds as symbols, season, date, time, weather,
    /// the favour bar with its value, the five round buttons with counts - filled with long sample texts.
    /// </summary>
    public static PanelContainer CornerSample(UiStyle style, IReadOnlyList<TimeChoice> choices, string date, string time, string favor)
    {
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(choices);
        var px = style.Tokens.Zones.RoundButtonPx;
        var (bar, _, _, _) = CreateTopBar(style, choices, _ => { });
        var block = new PanelContainer { Name = "CornerSample", ThemeTypeVariation = UiTheme.WorldPanel };
        var column = new VBoxContainer();
        var speeds = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        foreach (var button in bar.GetChild(0).GetChildren().OfType<Button>().ToList())
        {
            button.GetParent().RemoveChild(button);
            speeds.AddChild(button);
        }

        bar.Free();
        var icon = new Vector2(px * 0.6f, px * 0.6f);
        var dateRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        dateRow.AddChild(new GwIcon { Icon = UiIconChoiceIcon.Leaf, CustomMinimumSize = icon });
        dateRow.AddChild(new Label { Text = date, AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled });
        dateRow.AddChild(new Label { Text = time, AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled });
        dateRow.AddChild(new GwIcon { Icon = UiIconChoiceIcon.Storm, CustomMinimumSize = icon });
        var favorRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        favorRow.AddChild(new Label { Text = favor, AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled });
        favorRow.AddChild(new ProgressBar { ShowPercentage = false, Value = 40, CustomMinimumSize = new Vector2(style.Tokens.Zones.FavorBarWidth, px * 0.3f), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        favorRow.AddChild(new GwIcon { Icon = UiIconChoiceIcon.Thumb_up, CustomMinimumSize = icon, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        var menu = new GwRoundButton();
        menu.Setup(UiIconChoiceIcon.Menu, "ui.top.menu_tooltip", px);
        buttons.AddChild(menu);
        foreach (var theme in ScreenZones.Themes)
        {
            var round = new GwRoundButton();
            round.Setup(theme.Icon, theme.TitleKey, px);
            round.Count = CornerModel.Badge(120);
            buttons.AddChild(round);
        }

        var world = UiTheme.BuildWorld(style);
        favorRow.Theme = world;
        dateRow.Theme = world;
        column.AddThemeConstantOverride("separation", style.Tokens.Window.Gap / 2);
        column.AddChild(TimeBox(speeds, dateRow));
        column.AddChild(favorRow);
        column.AddChild(buttons);
        block.AddChild(column);
        return block;
    }

    /// <summary>
    /// Layout check only (A1683): an inhabitant card as <see cref="BuildCard"/> builds it - head with portrait, the
    /// question on top with whisper, conversation lines, the talk field with show and say, diary lines, every bar
    /// of the needs with its thumb - with long texts given by the check. Returns the panel and its talk field.
    /// </summary>
    public static (GwSidePanel Panel, LineEdit TalkField) CardSample(UiStyle style, string title, string doing, string question, string line, string talkHint, IReadOnlyList<string> barKeys)
    {
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(barKeys);
        var panel = new GwSidePanel { Name = "CardSample" };
        panel.Setup(title);
        var content = panel.Content;
        var head = new HBoxContainer();
        var portraitPx = (float)style.Tokens.Zones.PortraitPx * 1.25f;
        head.AddChild(new GwPortrait { CustomMinimumSize = new Vector2(portraitPx, portraitPx), SizeFlagsVertical = Control.SizeFlags.ShrinkBegin });
        var about = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        about.AddChild(new Label { Text = doing, AutowrapMode = TextServer.AutowrapMode.WordSmart, AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled });
        about.AddChild(new Label { Text = "ui.card.trying", ThemeTypeVariation = UiTheme.SmallLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart });
        about.AddChild(new CheckButton { Text = "ui.card.favourite" });
        head.AddChild(about);
        content.AddChild(head);
        content.AddChild(new Label { Text = question, ThemeTypeVariation = UiTheme.SubheaderLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart, AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled });
        content.AddChild(new Button { Text = "ui.question.answer", SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin });
        content.AddChild(new Label { Text = "ui.card.talk", ThemeTypeVariation = UiTheme.SubheaderLabel });
        content.AddChild(new Label { Text = line, ThemeTypeVariation = UiTheme.SmallLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart, AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled });
        var talkRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        var field = new LineEdit { PlaceholderText = talkHint, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled };
        talkRow.AddChild(new Button { Text = "ui.card.point" });
        talkRow.AddChild(new Button { Text = "ui.card.talk_send" });
        content.AddChild(field);
        content.AddChild(talkRow);
        content.AddChild(new Label { Text = "ui.card.diary", ThemeTypeVariation = UiTheme.SubheaderLabel });
        for (var i = 0; i < style.Tokens.Window.CardDiaryLines; i++)
        {
            content.AddChild(new Label { Text = line, ThemeTypeVariation = UiTheme.SmallLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart, AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled });
        }

        foreach (var key in barKeys)
        {
            var bar = new GwValueBar();
            bar.Setup(key, translate: true, CardModel.KindOf(key, style.Tokens.Bars), style.Tokens.Window.CardBarWidth, style.FontPx(UiFontSizeId.Body));
            bar.Show(10, BarLook.Bad, UiTheme.ToGodot(style.Color(UiColorId.Positive)), UiTheme.ToGodot(style.Color(UiColorId.Attention)));
            content.AddChild(bar);
        }

        return (panel, field);
    }

    /// <summary>
    /// Smoke run only: the corners (A1682). Portraits top left, one per inhabitant; the time block top right with
    /// the five round buttons; each window button opens its window below it, the chronicle with its timeline tab, the
    /// card as a tab of the inhabitants; a portrait click opens that card; nothing overlaps and nothing covers the
    /// rectangle in the middle. Leaves the layout as <paramref name="settings"/> say. Empty when all holds.
    /// </summary>
    public async Task<string> CheckCornersAsync(PlayerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_style is null || _topBar is null || _feed is null)
        {
            return "screen not set up";
        }

        async Task Frames()
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Refresh();
            Layout();
        }

        static Rect2 Box(Control c) => new(c.Position, c.Size);

        _card?.Close();
        ApplySettings(settings, _style);
        await Frames();
        try
        {
            var view = GetViewport().GetVisibleRect().Size;
            var (mx, my, mw, mh) = CornerModel.Middle(view.X, view.Y, _style.Tokens.Zones.MiddleShare);
            var middle = new Rect2((float)mx, (float)my, (float)mw, (float)mh);
            var log = _sideBar.PanelOf(ScreenZones.Pinned);
            var rows = _feed.Inhabitants();
            if (_topBar.Visible || _sideBar.Visible || !_corner.Visible || !_portraits.Visible || _portraits.Count + _portraits.More != rows.Count)
            {
                return $"the corners are not shown (top bar {_topBar.Visible}, side bar {_sideBar.Visible}, portraits {_portraits.Count} and {_portraits.More} more of {rows.Count})";
            }

            if (_corner.Position.X < view.X / 2 || _portraits.Position.X > view.X / 2 || log.Position.X > view.X / 2 || log.Position.Y < view.Y / 2)
            {
                return $"a corner is not in its corner (time block {Box(_corner)}, portraits {Box(_portraits)}, log {Box(log)})";
            }

            if (_timeButtons.Any(b => !_cornerSpeed.IsAncestorOf(b.Button)) || !_cornerDate.IsAncestorOf(_date) || _cornerButtons.GetChildCount() != 1 + ScreenZones.Themes.Count)
            {
                return "the time block misses its speeds, its date or one of the five round buttons";
            }

            var questions = CornerModel.Badge(_feed.Questions().Count);
            if (((GwRoundButton)_themeButtons["questions"]).Count != questions)
            {
                return $"the questions button shows '{((GwRoundButton)_themeButtons["questions"]).Count}', the world has '{questions}'";
            }

            // The checks below take many frames while the world runs on: after the question count, which they would leave stale.
            // A1762 (Marcel W2183): the time block ends at the safe margin and keeps that edge and its width while the
            // clock and the date show any digits - nothing jitters, nothing leaves the picture.
            var steady = await SteadyCornerProblem(view);
            if (steady.Length > 0)
            {
                return steady;
            }

            // TL #26917: the same in a window, not only full screen - laid out for window sizes 1280 to 1920 wide.
            var windows = await WindowSizesProblem();
            if (windows.Length > 0)
            {
                return windows;
            }

            // B2815 (Marcel W2208): the closed log keeps its size whatever lines arrive, a short one or a very long one.
            var logBefore = log.Size;
            var tick = _presenter?.Host?.World.Tick ?? 0;
            _log?.AddHint(null, LogModel.NoteHint, "ui.log.empty", new Dictionary<string, string>(), tick);
            _log?.AddHint(null, LogModel.NoteHint, "msg.share.refused", new Dictionary<string, string> { ["reason"] = string.Join(' ', Enumerable.Repeat("eine sehr lange Begruendung", 12)) }, tick);
            RedrawLog();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if ((log.Size - logBefore).Abs().Length() > 0.5f)
            {
                return $"the closed log changed its size from {logBefore} to {log.Size} when a long line came";
            }

            string Free(params (string Name, Control Part)[] parts)
            {
                var boxes = parts.Where(p => p.Part.Visible).Select(p => (p.Name, Box: Box(p.Part))).ToList();
                foreach (var (a, b) in boxes.SelectMany((a, i) => boxes.Skip(i + 1).Select(b => (a, b))))
                {
                    if (a.Box.Intersects(b.Box))
                    {
                        return $"{a.Name} {a.Box} overlaps {b.Name} {b.Box}";
                    }
                }

                return boxes.FirstOrDefault(b => b.Box.Intersects(middle)) is { Name: not null } inside
                    ? $"{inside.Name} {inside.Box} reaches into the middle {middle}"
                    : string.Empty;
            }

            var free = Free(("time block", _corner), ("portraits", _portraits), ("log", log));
            if (free.Length > 0)
            {
                return free;
            }

            // Every window button opens its window below the time block; the second press closes it.
            foreach (var theme in ScreenZones.Themes)
            {
                _themeButtons[theme.Id].EmitSignal(BaseButton.SignalName.Pressed);
                await Frames();
                var open = _sideBar.OpenKey is { } key ? _sideBar.PanelOf(key) : null;
                if (open is null || ScreenZones.ThemeOf(_sideBar.OpenKey) != theme)
                {
                    return $"the {theme.Id} button opened '{_sideBar.OpenKey}'";
                }

                free = Free(("time block", _corner), ("portraits", _portraits), ("log", log), ($"{_sideBar.OpenKey} window", open));
                if (free.Length > 0)
                {
                    return free;
                }

                if (theme.Id == "chronicle")
                {
                    var tabs = open.Tabs.GetChildren().OfType<Button>().ToList();
                    if (!open.Tabs.Visible || tabs.Count != 3)
                    {
                        return $"the chronicle window shows {tabs.Count} tabs (chronicle, timeline, statistics)";
                    }

                    tabs[1].EmitSignal(BaseButton.SignalName.Pressed);
                    await Frames();
                    if (_sideBar.OpenKey != ScreenZones.Timeline || _timelineList.GetChildCount() == 0)
                    {
                        return "the timeline tab did not open or is empty";
                    }

                    // A1343 8c: the statistics tab opens and shows its lines (or the calm empty text before the first day).
                    tabs[2].EmitSignal(BaseButton.SignalName.Pressed);
                    await Frames();
                    if (_sideBar.OpenKey != ScreenZones.Statistics || _statisticsList.GetChildCount() == 0)
                    {
                        return "the statistics tab did not open or is empty";
                    }
                }

                _themeButtons[theme.Id].EmitSignal(BaseButton.SignalName.Pressed);
                await Frames();
                if (_sideBar.OpenKey is not null)
                {
                    return $"the second press of {theme.Id} left '{_sideBar.OpenKey}' open";
                }
            }

            // Help and gifts from the menu stand in the same place.
            OpenHelp();
            await Frames();
            if (_sideBar.OpenKey != ScreenZones.FromMenu)
            {
                return "help and gifts did not open in the window's place";
            }

            // A click on a portrait opens that inhabitant's card in the same place.
            var who = rows[^1].Id;
            _portraits.RowButtons[^1].EmitSignal(BaseButton.SignalName.Pressed);
            await Frames();
            var cardPanel = _sideBar.PanelOf(ScreenZones.Card);
            if (_card is not null || _sideBar.OpenKey != ScreenZones.Card || _cardId != who || _talkInput is null || !cardPanel.IsAncestorOf(_talkInput))
            {
                return $"the portrait click did not open the card of {who} (open: '{_sideBar.OpenKey}', card of '{_cardId}')";
            }

            return Free(("time block", _corner), ("portraits", _portraits), ("log", log), ("card", cardPanel));
        }
        finally
        {
            _sideBar.Open(null);
            ApplySettings(settings, _style);
            _lastCardId = null;
        }
    }

    /// <summary>Help and gifts (the pause menu's entry, TL #23224): its window in the corner layout's place, or beside the side bar.</summary>
    public void OpenHelp()
    {
        _sideBar.Open(ScreenZones.FromMenu);
        Layout();
    }
}
