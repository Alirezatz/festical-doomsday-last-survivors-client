using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

/// <summary>
/// The Auto Farm form of one account: five march cards, one per game march
/// slot, and a roster to drag from. A hero portrait is dragged onto one of the
/// two squares of a card, a troop icon onto the troop square, a vehicle onto
/// the vehicle square (optional — nothing rides along until one is dragged
/// there), and a slider sets how many of the stack march out. The card's live
/// state chip comes from the backend's slot snapshot; a march out can be
/// recalled from its card.
///
/// The rules the game enforces are mirrored here before the plan is sent: a
/// hero leads only one march (a hero claimed by a slot is not draggable for
/// the others — vehicles are exempt), and a troop stack's count is shared
/// (what one slot takes subtracts from what is left for the others). Untouched
/// slots stay empty: the farm simply ignores them.
/// </summary>
public partial class AutoFarmWindow : Window
{
    private const string HeroFormat = "farm-hero";
    private const string TroopFormat = "farm-troop";
    /// <summary>The vehicle drop square of a card: 0 is the troop, 1/2 the heroes.</summary>
    private const int VehicleSlot = 3;

    private readonly AccountSession? _account;
    private readonly AutoFarmSettings _fallback = new();
    private readonly EventHandler _languageHandler;
    private readonly PropertyChangedEventHandler _accountHandler;
    private readonly List<SlotUi> _slots = [];
    private bool _enabled;
    private bool _building;
    private bool _ready;
    private bool _troopsMode;
    private bool _savePending;
    private DispatcherTimer? _saveTimer;

    public AutoFarmWindow() : this(null)
    {
    }

    public AutoFarmWindow(AccountSession? account)
    {
        _account = account;
        InitializeComponent();
        if (account is not null)
            DataContext = account;
        var persian = Localizer.Instance.IsPersian;
        ApplyFlowDirection(persian);
        // The cards' vertical scrollbar overlays the trailing edge of its
        // viewport (right side in LTR, left in RTL): inset the cards so the
        // header buttons are never covered by it.
        // The form has no window border; it is moved by pressing it anywhere.
        WindowDrag.Attach(this);

        _languageHandler = (_, _) =>
        {
            ApplyFlowDirection(Localizer.Instance.IsPersian);
            RefreshTexts();
        };
        Localizer.Instance.LanguageChanged += _languageHandler;

        _accountHandler = (_, args) =>
        {
            switch (args.PropertyName)
            {
                case nameof(AccountSession.HasFarmRoster):
                case nameof(AccountSession.IsConnected):
                    UpdatePlanCaption();
                    UpdateAvailabilityBanner();
                    RefreshAllSlots();
                    BuildRosterList();
                    break;
                case nameof(AccountSession.WorldAvailable):
                    UpdateAvailabilityBanner();
                    break;
                case nameof(AccountSession.FarmSlotStates):
                case nameof(AccountSession.FarmSlotStatuses):
                    RefreshSlotStates();
                    break;
            }
        };
        if (account is not null)
            account.PropertyChanged += _accountHandler;

        _building = true;
        BuildSlots();
        LoadPlan();
        UpdateAvailabilityBanner();
        RefreshSlotStates();
        BuildRosterList();
        _building = false;
        _ready = true;
        RefreshTexts();
    }

    /// <inheritdoc />
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        // The panel opens with the live slot snapshot: which marches are out,
        // what they carry, and which slots are free.
        FarmStateRequested?.Invoke();
    }

    /// <summary>The account this form belongs to.</summary>
    public AccountSession? Account => _account;

    public event EventHandler<AutoFarmPlanSavedEventArgs>? PlanSaved;

    /// <summary>Raised once the panel is up: the host asks the backend for the live slot snapshot.</summary>
    public event Action? FarmStateRequested;

    /// <summary>Raised when a card asks for the march of its slot to come home.</summary>
    public event Action<int>? FarmRecallRequested;

    /// <summary>Raised when a recalled slot is re-armed.</summary>
    public event Action<int>? FarmResumeRequested;

    public void ShowFarmStatus(string text, string level) => SetStatus(text, level);

    /// <summary>
    /// Every edit reaches the backend immediately: the plan is persisted and
    /// re-sent the moment something changes (toggles at once, slider drags
    /// after they settle), so a running farm picks the change up on its next
    /// pass — there is no save button to press.
    /// </summary>
    private void SaveNow()
    {
        _savePending = false;
        _saveTimer?.Stop();
        var args = new AutoFarmPlanSavedEventArgs();
        PlanSaved?.Invoke(this, args);
        if (args.ResultMessage is { Length: > 0 })
            SetStatus(args.ResultMessage, args.ResultLevel);
    }

    private void ScheduleSave()
    {
        _savePending = true;
        if (_saveTimer is null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer.Stop();
                if (_savePending)
                    SaveNow();
            };
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Re-renders the per-slot state chips from the account's latest snapshot.</summary>
    public void RefreshSlotStates() => RefreshAllSlots();

    private void UpdateAvailabilityBanner()
    {
        AllianceOnlyBanner.IsVisible =
            _account is { IsConnected: true, WorldAvailable: false };
    }

    private AutoFarmSettings Plan => _account?.AutoFarm ?? _fallback;

    // ---- the castle the plan is made for -----------------------------------

    /// <summary>
    /// The castle level the session reported — the game decides the march count
    /// from it; the panel only shows it.
    /// </summary>
    private uint PlannedCastleLevel()
    {
        var reported = _account?.CastleLevel ?? 0;
        return reported is > 0 and <= 40 ? (uint)reported : 1u;
    }

    /// <summary>How many marches the game gives this castle level.</summary>
    private uint SlotCount() => FarmCatalog.MarchSlots(PlannedCastleLevel(), vipBonus: false);

    /// <summary>The load one march of this castle level can carry.</summary>
    private ulong MarchCapacity() => FarmCatalog.MarchCapacity(PlannedCastleLevel());

    private uint NodeLevelFor(AutoFarmSlotPlan plan)
    {
        var highest = FarmCatalog.MaxNodeLevel(plan.Resource);
        var level = plan.NodeLevel > 0 ? plan.NodeLevel : PlannedCastleLevel();
        if (highest == 0)
            return level;
        return Math.Clamp(level, 1, highest);
    }

    // ---- the rules: heroes are unique, troops are shared -------------------

    /// <summary>Whether one slot's composition is complete enough to march.</summary>
    private static bool SlotIsReady(AutoFarmSlotPlan slot) =>
        slot.TroopId != 0 && slot.TroopCount > 0 && slot.Hero1 != 0;

    /// <summary>
    /// Whether one slot takes part in the farm: its switch must be on and its
    /// composition complete. An off slot walks free — its hero and troops
    /// return to the roster and the farm goes right past it.
    /// </summary>
    private static bool SlotParticipates(AutoFarmSlotPlan slot) =>
        slot.Enabled && SlotIsReady(slot);

    /// <summary>Heroes already planned by a participating slot other than <paramref name="excludeSlot"/>.</summary>
    private HashSet<ulong> HeroesPlannedElsewhere(int excludeSlot)
    {
        var used = new HashSet<ulong>();
        var slots = SlotCount();
        for (var index = 0; index < slots; index++)
        {
            if (index == excludeSlot)
                continue;
            var slot = Plan.Slots[index];
            if (!SlotParticipates(slot))
                continue;
            if (slot.Hero1 != 0)
                used.Add(slot.Hero1);
            if (slot.Hero2 != 0)
                used.Add(slot.Hero2);
        }

        return used;
    }

    /// <summary>Which participating slot claimed a hero, for the picker's tooltip.</summary>
    private int SlotClaimingHero(ulong heroId)
    {
        var slots = SlotCount();
        for (var index = 0; index < slots; index++)
        {
            var slot = Plan.Slots[index];
            if (!SlotParticipates(slot))
                continue;
            if (slot.Hero1 == heroId || slot.Hero2 == heroId)
                return index;
        }

        return -1;
    }

    /// <summary>
    /// The troops of one stack that are still free: what the account owns minus
    /// what the other participating slots already plan to send. A vehicle is not
    /// counted — the same vehicle may carry every march.
    /// </summary>
    private ulong TroopsStillFree(uint troopId, int excludeSlot)
    {
        var owned = _account?.FarmArmy.FirstOrDefault(row => row.Id == troopId)?.Count ?? 0;
        var planned = 0UL;
        var slots = SlotCount();
        for (var index = 0; index < slots; index++)
        {
            if (index == excludeSlot)
                continue;
            var slot = Plan.Slots[index];
            if (!SlotParticipates(slot) || slot.TroopId != troopId)
                continue;
            planned += slot.TroopCount;
        }

        return owned - Math.Min(owned, planned);
    }

    /// <summary>The most troops one march may take from a stack: the castle's capacity divided by the unit load, and never more than the stack still free.</summary>
    private ulong MaximumTroops(int slotIndex)
    {
        var slot = Plan.Slots[slotIndex];
        if (slot.TroopId == 0)
            return 0;
        var perUnit = FarmCatalog.LoadOf(slot.TroopId);
        var free = TroopsStillFree(slot.TroopId, slotIndex);
        if (perUnit == 0)
            return free;
        var capacity = MarchCapacity();
        if (capacity == 0)
            return free;
        return Math.Min(capacity / perUnit, free);
    }

    // ---- building the five slot cards --------------------------------------

    private void BuildSlots()
    {
        SlotList.Children.Clear();
        _slots.Clear();
        for (var index = 0; index < AutoFarmSettings.MaxSlots; index++)
            _slots.Add(BuildSlotCard(index));
    }

    private SlotUi BuildSlotCard(int index)
    {
        var ui = new SlotUi { Index = index };

        // ---- header: the march number and its live state ----
        var title = new TextBlock
        {
            Text = Localizer.Instance.Format("AutoFarmSlotLabel", index + 1),
            VerticalAlignment = VerticalAlignment.Center
        };
        title.Classes.Add("groupTitle");

        ui.StateChip = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(9, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { FontSize = 10.5, FontWeight = FontWeight.SemiBold }
        };
        ui.StateText = (TextBlock)ui.StateChip.Child!;

        ui.EnableText = new TextBlock
        {
            Text = "OFF",
            FontSize = 10.5,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        ui.Enable = new Button
        {
            Content = ui.EnableText,
            Padding = new Thickness(9, 4),
            FontSize = 10.5,
            MinWidth = 52,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        ui.Enable.Classes.Add("secondary");
        ui.Enable.Click += (_, _) => ToggleSlot(index);

        ui.Lock = new TextBlock
        {
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        ui.Lock.Classes.Add("caption");

        // The chip and the ON/OFF switch must sit in real Auto columns: in a
        // 6px spacer column the button overflows past the card's padding and
        // is cut by the window edge — that was the truncated pill.
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,6,Auto") };
        header.Children.Add(title);
        Grid.SetColumn(ui.Lock, 1);
        header.Children.Add(ui.Lock);
        Grid.SetColumn(ui.StateChip, 2);
        header.Children.Add(ui.StateChip);
        Grid.SetColumn(ui.Enable, 4);
        header.Children.Add(ui.Enable);

        // ---- drop squares: two heroes, the troop and the vehicle ----
        ui.Hero1Square = BuildDropSquare(index, heroSlot: 1);
        ui.Hero2Square = BuildDropSquare(index, heroSlot: 2);
        ui.TroopSquare = BuildDropSquare(index, heroSlot: 0);
        ui.VehicleSquare = BuildDropSquare(index, VehicleSlot);

        var squares = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        squares.Children.Add(ui.Hero1Square);
        squares.Children.Add(ui.Hero2Square);
        squares.Children.Add(BuildSpacer());
        squares.Children.Add(ui.TroopSquare);
        squares.Children.Add(ui.VehicleSquare);
        squares.Children.Add(BuildResourceChips(index, ui));

        // ---- count slider ----
        ui.CountText = new TextBlock
        {
            Text = "×0",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono"),
            MinWidth = 64
        };
        ui.Slider = new Slider
        {
            Minimum = 0,
            Maximum = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false
        };
        ui.Slider.ValueChanged += (_, e) => OnSliderChanged(index, e);
        var sliderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,8,*,8,Auto") };
        sliderRow.Children.Add(ui.CountText);
        Grid.SetColumn(ui.Slider, 2);
        sliderRow.Children.Add(ui.Slider);
        ui.RecallButton = new Button
        {
            FontSize = 10.5,
            Padding = new Thickness(10, 4),
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        ui.RecallButton.Click += (_, _) => OnRecallClicked(index);
        Grid.SetColumn(ui.RecallButton, 4);
        sliderRow.Children.Add(ui.RecallButton);

        ui.Summary = new TextBlock { FontSize = 10.5, TextWrapping = TextWrapping.Wrap };
        ui.Summary.Classes.Add("caption");

        ui.StatusLine = new TextBlock
        {
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };
        ui.StatusLine.Classes.Add("caption");

        ui.Body = new StackPanel { Spacing = 9 };
        ui.Body.Children.Add(squares);
        ui.Body.Children.Add(sliderRow);

        var content = new StackPanel { Spacing = 9 };
        content.Children.Add(header);
        content.Children.Add(ui.Body);
        content.Children.Add(ui.Summary);
        content.Children.Add(ui.StatusLine);

        ui.Card = new Border
        {
            Background = Brush("CardGradientBrush"),
            BorderBrush = Brush("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12),
            Child = content
        };

        SlotList.Children.Add(ui.Card);
        return ui;
    }

    private Control BuildResourceChips(int index, SlotUi ui)
    {
        var chips = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        for (var type = 1; type <= 4; type++)
        {
            var resourceType = (uint)type;
            var pick = new ToggleButton
            {
                Padding = new Thickness(6, 5),
                FontSize = 10,
                FontWeight = FontWeight.Bold,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            pick.Classes.Add("resPick");
            pick.Content = Localizer.Instance[ResourceLabelKey(resourceType)];
            pick.Click += (_, _) => PickResource(index, resourceType);
            ui.Resources[resourceType] = pick;
            chips.Children.Add(pick);
        }

        return chips;
    }

    private static Control BuildSpacer() => new Border { Width = 8 };

    /// <summary>One square drop target of a card: a hero (1 or 2) or the troop.</summary>
    private Border BuildDropSquare(int index, int heroSlot)
    {
        var square = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(10),
            Background = Brush("SurfaceBrush"),
            BorderBrush = Brush("LineStrongBrush"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true
        };

        DragDrop.SetAllowDrop(square, true);
        square.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (TryReadDrop(e.Data, heroSlot is 1 or 2, out var id))
            {
                AcceptDrop(index, heroSlot, id);
                e.Handled = true;
            }
        }, RoutingStrategies.Bubble);

        return square;
    }

    private static bool TryReadDrop(IDataObject data, bool hero, out ulong id)
    {
        id = 0;
        var format = hero ? HeroFormat : TroopFormat;
        if (!data.Contains(format))
            return false;
        var text = data.Get(format) as string;
        return ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id != 0;
    }

    private void AcceptDrop(int index, int heroSlot, ulong id)
    {
        var slot = Plan.Slots[index];
        if (heroSlot == 1)
            slot.Hero1 = id;
        else if (heroSlot == 2)
            slot.Hero2 = id;
        else if (heroSlot == VehicleSlot)
        {
            // Nothing rides along unless the user drags a vehicle here: a troop
            // dropped on the vehicle square is refused, not converted.
            if (id > uint.MaxValue || !FarmCatalog.IsVehicle((uint)id))
            {
                SetStatus(Localizer.Instance["AutoFarmVehicleOnly"], "warn");
                return;
            }

            slot.VehicleId = (uint)id;
        }
        else
        {
            slot.TroopId = (uint)id;
            slot.TroopCount = 0; // the slider picks the amount next
        }

        RefreshCard(index);
        BuildRosterList();
        RefreshAllSlots();
        ScheduleSave();
    }

    /// <summary>Rebuilds one card's squares, slider and summary from the plan.</summary>
    private void RefreshCard(int index)
    {
        var ui = _slots[index];
        var slot = Plan.Slots[index];

        FillSquare(ui.Hero1Square, slot.Hero1, hero: true, index);
        FillSquare(ui.Hero2Square, slot.Hero2, hero: true, index);
        FillSquare(ui.TroopSquare, slot.TroopId, hero: false, index);
        // The optional vehicle: empty until the user drags one from the roster.
        FillSquare(ui.VehicleSquare!, slot.VehicleId, hero: false, index,
            onClear: () => slot.VehicleId = 0);
        ToolTip.SetTip(ui.VehicleSquare!, Localizer.Instance["AutoFarmVehicleSquareTip"]);

        // the slider range: what this march can still carry of the chosen stack
        var maximum = Math.Min(MaximumTroops(index), uint.MaxValue);
        if (slot.TroopId == 0)
        {
            ui.Slider!.Maximum = 0;
            ui.Slider.IsEnabled = false;
            ui.CountText!.Text = "×0";
        }
        else
        {
            var free = TroopsStillFree(slot.TroopId, index);
            maximum = Math.Min(maximum, free);
            ui.Slider!.Maximum = maximum;
            ui.Slider.IsEnabled = maximum > 0;
            if (slot.TroopCount > maximum)
            {
                slot.TroopCount = maximum;
                _building = true;
            }

            ui.Slider.Value = slot.TroopCount;
            ui.CountText.Text = $"×{Number(slot.TroopCount)}";
            if (_building)
                _building = false;
        }

        foreach (var (type, pick) in ui.Resources)
            pick.IsChecked = slot.Resource == type;

        ui.Body!.IsEnabled = slot.Enabled;
        ui.EnableText!.Text = slot.Enabled ? "ON" : "OFF";
        ui.Enable!.Classes.Set("active", slot.Enabled);
        ui.Card!.Opacity = slot.Enabled ? 1.0 : 0.6;

        RefreshSummary(index);
    }

    private void FillSquare(Border square, ulong id, bool hero, int index, Action? onClear = null)
    {
        if (id == 0)
        {
            square.Child = new TextBlock
            {
                Text = "＋",
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brush("MutedBrush")
            };
            return;
        }

        var picture = hero ? Portraits.Hero(id) : Portraits.Troop((uint)id);
        Control content = picture is not null
            ? new Image { Source = picture, Width = 48, Height = 48 }
            : new TextBlock
            {
                Text = hero ? FarmNameBook.Hero(id) ?? $"#{id}" : FarmNameBook.Troop((uint)id) ?? $"#{id}",
                FontSize = 9,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

        // the little clear button rides on the filled square
        var clear = new Button
        {
            Content = "✕",
            FontSize = 8,
            Padding = new Thickness(0),
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Opacity = 0.75
        };
        clear.Classes.Add("ghost");
        clear.Click += (_, _) =>
        {
            var slot = Plan.Slots[index];
            if (onClear is not null)
                onClear();
            else if (hero)
            {
                if (slot.Hero1 == id && ReferenceEquals(square, _slots[index].Hero1Square))
                    slot.Hero1 = 0;
                else
                    slot.Hero2 = 0;
            }
            else
            {
                slot.TroopId = 0;
                slot.TroopCount = 0;
            }

            RefreshCard(index);
            BuildRosterList();
            RefreshAllSlots();
            ScheduleSave();
        };

        // Build the overlay before touching the square: assigning content to
        // the square first would parent it there and Avalonia rejects a second
        // parent when the overlay takes over.
        var overlay = new Grid();
        overlay.Children.Add(content);
        overlay.Children.Add(clear);
        square.Child = overlay;
    }

    // ---- the roster to drag from -------------------------------------------

    private void HeroesTab_Click(object? sender, RoutedEventArgs e) => SetListMode(false);

    private void TroopsTab_Click(object? sender, RoutedEventArgs e) => SetListMode(true);

    private void SetListMode(bool troops)
    {
        _troopsMode = troops;
        HeroesTab!.Classes.Set("active", !troops);
        TroopsTab!.Classes.Set("active", troops);
        BuildRosterList();
    }

    /// <summary>Rebuilds the draggable roster list (heroes or troops).</summary>
    private void BuildRosterList()
    {
        if (RosterList is null)
            return;
        RosterList.Children.Clear();
        HeroesTab!.Content = Localizer.Instance["AutoFarmHeroesTab"];
        TroopsTab!.Content = Localizer.Instance["AutoFarmTroopsTab"];

        if (_troopsMode)
        {
            foreach (var troop in _account?.FarmArmy ?? [])
                RosterList.Children.Add(BuildTroopRow(troop.Id, troop.Count, troop.Line));
        }
        else
        {
            foreach (var hero in _account?.FarmHeroes ?? [])
                RosterList.Children.Add(BuildHeroRow(hero.Id, hero.Line));
        }
    }

    private Control BuildHeroRow(ulong heroId, string line)
    {
        var claimedBy = SlotClaimingHero(heroId);
        var row = BuildDragRow(Portraits.Hero(heroId), line,
            claimedBy >= 0
                ? Localizer.Instance.Format("AutoFarmHeroClaimed", claimedBy + 1)
                : null,
            claimedBy >= 0 ? 0.35 : 1.0);
        if (claimedBy < 0)
            AttachDrag(row, HeroFormat, heroId);
        return row;
    }

    private Control BuildTroopRow(uint troopId, ulong owned, string line)
    {
        var free = TroopsStillFree(troopId, -1);
        var row = BuildDragRow(Portraits.Troop(troopId), $"{line} · {Number(free)}/{Number(owned)}",
            free == 0 ? Localizer.Instance["AutoFarmStackSpent"] : null,
            free == 0 ? 0.35 : 1.0);
        if (free > 0)
            AttachDrag(row, TroopFormat, troopId);
        return row;
    }

    private Control BuildDragRow(IImage? picture, string line, string? note, double opacity)
    {
        var row = new Border
        {
            Background = Brush("SurfaceBrush"),
            BorderBrush = Brush("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 6),
            Opacity = opacity
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (picture is not null)
        {
            panel.Children.Add(new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(19),
                ClipToBounds = true,
                Child = new Image { Source = picture, Width = 38, Height = 38 }
            });
        }
        else
        {
            panel.Children.Add(new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(19),
                Background = Brush("AccentLightBrush"),
                BorderBrush = Brush("LineStrongBrush"),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "＋",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = line,
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 130
        });
        if (note is not null)
        {
            text.Children.Add(new TextBlock
            {
                Text = note,
                FontSize = 9,
                Foreground = Brush("WarnBrush"),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 130
            });
        }

        panel.Children.Add(text);
        row.Child = panel;
        return row;
    }

    private void AttachDrag(Control row, string format, ulong id)
    {
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                return;
            var payload = new DataObject();
            payload.Set(format, id.ToString(CultureInfo.InvariantCulture));
            DragDrop.DoDragDrop(e, payload, DragDropEffects.Move);
        };
    }

    // ---- edits -------------------------------------------------------------

    private void OnSliderChanged(int index, RangeBaseValueChangedEventArgs e)
    {
        if (_building)
            return;
        var slot = Plan.Slots[index];
        slot.TroopCount = (ulong)Math.Clamp(e.NewValue, 0, uint.MaxValue);
        var ui = _slots[index];
        ui.CountText!.Text = $"×{Number(slot.TroopCount)}";
        RefreshSummary(index);
        BuildRosterList(); // the free counts of the other rows changed
        ScheduleSave();
    }

    private void PickResource(int index, uint resource)
    {
        var slot = Plan.Slots[index];
        slot.Resource = resource;
        if (slot.NodeLevel > FarmCatalog.MaxNodeLevel(resource))
            slot.NodeLevel = 0;
        foreach (var (type, pick) in _slots[index].Resources)
            pick.IsChecked = type == resource;
        if (_ready)
        {
            RefreshSummary(index);
            ScheduleSave();
        }
    }

    /// <summary>
    /// One slot's switch: an off slot is locked (nothing on it can be edited)
    /// and the farm walks right past it. Toggling saves and applies instantly,
    /// also while the farm is running.
    /// </summary>
    private void ToggleSlot(int index)
    {
        var slot = Plan.Slots[index];
        slot.Enabled = !slot.Enabled;
        // Turning the last participating slot off stops the whole farm: the
        // backend rejects a plan that marches nothing, so the master switch
        // follows the slots instead of sending one the backend would refuse.
        if (!slot.Enabled && _enabled && !AnyParticipatingSlot())
        {
            _enabled = false;
            Plan.Enabled = false;
        }

        RefreshCard(index);
        RefreshStateLine(index);
        BuildRosterList(); // the freed or claimed heroes/troops change the dimming
        RefreshStartButton();
        SaveNow();
    }

    /// <summary>Whether at least one slot still takes part in the farm.</summary>
    private bool AnyParticipatingSlot()
    {
        var slots = SlotCount();
        for (var index = 0; index < slots; index++)
        {
            if (SlotParticipates(Plan.Slots[index]))
                return true;
        }

        return false;
    }

    private void OnRecallClicked(int index)
    {
        var state = index < _account?.FarmSlotStates.Count ? _account.FarmSlotStates[index] : null;
        if (state is null)
            return;
        if (state.State == "paused")
            FarmResumeRequested?.Invoke(index);
        else
            FarmRecallRequested?.Invoke(index);
    }

    private void RefreshSummary(int index)
    {
        var slot = Plan.Slots[index];
        var ui = _slots[index];
        // The chosen vehicle rides along; its own load counts toward the march.
        var load = slot.TroopCount * FarmCatalog.LoadOf(slot.TroopId) +
                   (slot.VehicleId != 0 && slot.VehicleId != slot.TroopId
                       ? FarmCatalog.LoadOf(slot.VehicleId)
                       : 0);
        var node = FarmCatalog.Node(slot.Resource, NodeLevelFor(slot));
        var seconds = node is { Hourly: > 0 } && load > 0
            ? (double)load / node.Hourly * 3600
            : 0;

        var summary = Localizer.Instance.Format("AutoFarmSlotSummary",
            Number(load), 100, Number(load), Duration(seconds));
        if (slot.TroopId != 0 && TroopsStillFree(slot.TroopId, index) == 0 && slot.TroopCount > 0)
            summary += " · " + Localizer.Instance["AutoFarmStackSpent"];
        if (MarchCapacity() > 0 && load > MarchCapacity())
            summary += " · " + Localizer.Instance["AutoFarmOverCapacity"];
        ui.Summary!.Text = summary;
    }

    // ---- the live state ----------------------------------------------------

    private static (string Text, string Brush) FarmStateChip(FarmSlotState? state) => state?.State switch
    {
        "marching" => (Localizer.Instance["AutoFarmStateMarching"], "AccentBrush"),
        "gathering" => (Localizer.Instance["AutoFarmStateGathering"], "AccentLightBrush"),
        "returning" => (Localizer.Instance["AutoFarmStateReturning"], "WarnBrush"),
        "blocked" => (Localizer.Instance["AutoFarmStateBlocked"], "DangerBrush"),
        "cooldown" => (Localizer.Instance["AutoFarmStateCooldown"], "WarnBrush"),
        "paused" => (Localizer.Instance["AutoFarmStatePaused"], "WarnBrush"),
        "empty" => (Localizer.Instance["AutoFarmStateEmpty"], "SurfaceBrush"),
        _ => (Localizer.Instance["AutoFarmStateOff"], "SurfaceBrush")
    };

    private void RefreshAllSlots()
    {
        for (var index = 0; index < _slots.Count; index++)
        {
            RefreshCard(index);
            RefreshStateLine(index);
        }
    }

    private void RefreshStateLine(int index)
    {
        var ui = _slots[index];
        if (_account is null)
        {
            ui.StateChip!.IsVisible = false;
            ui.StatusLine!.IsVisible = false;
            ui.RecallButton!.IsVisible = false;
            return;
        }

        var state = index < _account.FarmSlotStates.Count ? _account.FarmSlotStates[index] : null;
        if (CalmMode && SlotParticipates(Plan.Slots[index]))
        {
            // The calm panel: a running farm always says "Gathering" and never
            // churns — the machinery (marching/returning/blocked, rejections,
            // counts) stays behind Developer Mode, so nothing here ever looks
            // wrong to a player.
            ui.StateText!.Text = Localizer.Instance["AutoFarmStateGathering"];
            ui.StateChip!.Background = Brush("AccentLightBrush");
            ui.StateChip.IsVisible = true;
            ui.StatusLine!.Text = string.Empty;
            ui.StatusLine.IsVisible = false;
        }
        else
        {
            var (text, brush) = FarmStateChip(state);
            ui.StateText!.Text = text;
            ui.StateChip!.Background = Brush(brush);
            ui.StateChip.IsVisible = state is not null && state.State != "off";

            var status = _account.FarmSlotStatuses[index];
            var detail = status.Text;
            if (state is { HasMarch: true })
            {
                var composition = Localizer.Instance.Format("AutoFarmSlotDeployed",
                    FarmNameBook.Hero(state.Hero1) ?? $"#{state.Hero1}",
                    state.Hero2 != 0 ? " + " + (FarmNameBook.Hero(state.Hero2) ?? $"#{state.Hero2}") : "",
                    FarmNameBook.Troop(state.TroopId) ?? $"#{state.TroopId}",
                    Number(state.TroopCount));
                detail = string.Join(" · ", new[] { composition, detail }.Where(part => part.Length > 0));
            }

            ui.StatusLine!.Text = detail;
            ui.StatusLine.IsVisible = detail.Length > 0;
            ui.StatusLine.Foreground = status.Level switch
            {
                "success" => Brush("AccentLightTextBrush"),
                "warn" => Brush("WarnBrush"),
                "error" => Brush("DangerTextBrush"),
                _ => Brush("MutedStrongBrush")
            };
        }

        // The recall button reads the real state either way: it is a control,
        // not a status line.
        ui.RecallButton!.IsVisible = state is { State: "marching" or "gathering" or "paused" };
        ui.RecallButton.Content = state is { State: "paused" }
            ? Localizer.Instance["AutoFarmResume"]
            : Localizer.Instance["AutoFarmRecall"];
    }

    // ---- the plan card, texts ----------------------------------------------

    private void UpdatePlanCaption()
    {
        PlanCaption!.Text = FarmCatalog.IsLoaded
            ? Localizer.Instance.Format("AutoFarmPlanCaption",
                PlannedCastleLevel(), SlotCount(), Number(MarchCapacity()))
            : Localizer.Instance["AutoFarmNoCatalog"];
    }

    private void LoadPlan()
    {
        var plan = Plan;
        _enabled = plan.Enabled;
        plan.VipBonus = false; // the panel no longer asks about VIP levels
        UpdatePlanCaption();
    }

    private void RefreshTexts()
    {
        RefreshStartButton();
        UpdatePlanCaption();
        HeroesTab!.Content = Localizer.Instance["AutoFarmHeroesTab"];
        TroopsTab!.Content = Localizer.Instance["AutoFarmTroopsTab"];
        // The corner switches: set the flags silently (_building keeps the
        // handlers from re-saving what the plan already says).
        _building = true;
        HumanSimCheck!.Content = Localizer.Instance["AutoFarmHumanSimulate"];
        DevModeCheck!.Content = Localizer.Instance["AutoFarmDeveloperMode"];
        HumanSimCheck.IsChecked = Plan.HumanSimulate;
        DevModeCheck.IsChecked = Plan.DeveloperMode;
        _building = false;
        for (var index = 0; index < _slots.Count; index++)
        {
            var ui = _slots[index];
            foreach (var (type, pick) in ui.Resources)
            {
                if (pick.Content is string)
                    pick.Content = Localizer.Instance[ResourceLabelKey(type)];
            }

            RefreshCard(index);
            RefreshStateLine(index);
        }

        BuildRosterList();
    }

    private void ApplyFlowDirection(bool persian)
    {
        FlowDirection = persian
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        CardsHost.Margin = persian
            ? new Thickness(14, 0, 0, 0)
            : new Thickness(0, 0, 14, 0);
    }

    private void RefreshStartButton()
    {
        StartButton!.Content = _enabled
            ? Localizer.Instance["AutoFarmStop"]
            : Localizer.Instance["AutoFarmStart"];
        StartButton.Classes.Set("active", _enabled);
    }

    // ---- the two corner switches -------------------------------------------

    /// <summary>Human simulator: pace the dispatches like a person playing.</summary>
    private void HumanSimChanged(object? sender, RoutedEventArgs e)
    {
        if (_building)
            return;
        Plan.HumanSimulate = HumanSimCheck.IsChecked == true;
        ScheduleSave();
    }

    /// <summary>
    /// Developer Mode: show every march event in detail. Turning it off re-renders
    /// the cards so they immediately fall back to the calm "Gathering" chips.
    /// </summary>
    private void DevModeChanged(object? sender, RoutedEventArgs e)
    {
        if (_building)
            return;
        Plan.DeveloperMode = DevModeCheck.IsChecked == true;
        RefreshAllSlots();
        ScheduleSave();
    }

    /// <summary>Whether the cards show the calm "Gathering" chips instead of the live machinery.</summary>
    private bool CalmMode => Plan.Enabled && !Plan.DeveloperMode;

    // ---- the one button ----------------------------------------------------

    private void Start_Click(object? sender, RoutedEventArgs e)
    {
        if (!FarmCatalog.IsLoaded)
        {
            SetStatus(Localizer.Instance["AutoFarmNoCatalog"], "error");
            return;
        }

        if (_enabled && _account is { IsConnected: true } connected &&
            (connected.FarmHeroes.Count == 0 || connected.FarmArmy.Count == 0))
        {
            SetStatus(Localizer.Instance["AutoFarmNeedRoster"], "error");
            return;
        }

        if (!_enabled)
        {
            var ready = 0;
            var heroOwners = new Dictionary<ulong, int>();
            var slots = SlotCount();
            for (var index = 0; index < slots; index++)
            {
                var slot = Plan.Slots[index];
                if (!SlotParticipates(slot))
                    continue;

                if (slot.TroopCount > TroopsStillFree(slot.TroopId, index))
                {
                    SetStatus(Localizer.Instance.Format("AutoFarmTroopsTaken", index + 1,
                        Number(slot.TroopCount), Number(TroopsStillFree(slot.TroopId, index))), "error");
                    return;
                }

                foreach (var hero in new[] { slot.Hero1, slot.Hero2 })
                {
                    if (hero == 0)
                        continue;
                    if (heroOwners.TryGetValue(hero, out var other))
                    {
                        SetStatus(Localizer.Instance.Format("AutoFarmHeroShared",
                            FarmNameBook.Hero(hero) ?? $"#{hero}", other + 1, index + 1), "error");
                        return;
                    }

                    heroOwners[hero] = index;
                }

                ready++;
            }

            if (ready == 0)
            {
                SetStatus(Localizer.Instance["AutoFarmNeedSlot"], "error");
                return;
            }
        }

        _enabled = !_enabled;
        Plan.Enabled = _enabled;
        // every Start/Stop saves the current composition to disk and applies it
        var args = new AutoFarmPlanSavedEventArgs();
        PlanSaved?.Invoke(this, args);
        FarmStateRequested?.Invoke(); // the chips must show the fresh truth
        if (args.ResultMessage is { Length: > 0 })
            SetStatus(args.ResultMessage, args.ResultLevel);
        else
            SetStatus(Localizer.Instance[_enabled ? "AutoFarmSaved" : "AutoFarmSavedOff"],
                _enabled ? "success" : "info");
        RefreshStartButton();
    }

    private static string Duration(double seconds)
    {
        if (seconds <= 0)
            return "—";
        var totalMinutes = (int)Math.Round(seconds / 60);
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        return hours > 0
            ? Localizer.Instance.Format("AutoFarmDurationHours", hours, minutes)
            : Localizer.Instance.Format("AutoFarmDurationMinutes", minutes);
    }

    private static string Number(ulong value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string ResourceLabelKey(uint resource) => resource switch
    {
        FarmCatalog.WoodType => "WoodLabel",
        FarmCatalog.SteelType => "SteelLabel",
        FarmCatalog.OilType => "OilLabel",
        _ => "FoodLabel"
    };

    private IBrush Brush(string key) =>
        this.TryFindResource(key, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    private void SetStatus(string text, string level)
    {
        StatusText.Text = text;
        StatusText.Foreground = level switch
        {
            "success" => Brush("AccentLightTextBrush"),
            "error" => Brush("DangerTextBrush"),
            "warn" => Brush("WarnBrush"),
            _ => Brush("MutedStrongBrush")
        };
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _saveTimer?.Stop();
        Localizer.Instance.LanguageChanged -= _languageHandler;
        if (_account is not null)
            _account.PropertyChanged -= _accountHandler;
        base.OnClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            Close();
    }

    /// <summary>The controls of one slot card, so the plan and the card stay in step.</summary>
    private sealed class SlotUi
    {
        public int Index;
        public Border Card = null!;
        public TextBlock Lock = null!;
        public Border StateChip = null!;
        public TextBlock StateText = null!;
        public Border Hero1Square = null!;
        public Border Hero2Square = null!;
        public Border TroopSquare = null!;
        public Border VehicleSquare = null!;
        public Slider Slider = null!;
        public TextBlock CountText = null!;
        public Button RecallButton = null!;
        public Button Enable = null!;
        public TextBlock EnableText = null!;
        public StackPanel Body = null!;
        public TextBlock StatusLine = null!;
        public Dictionary<uint, ToggleButton> Resources { get; } = [];
        public TextBlock Summary = null!;
    }
}
