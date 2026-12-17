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
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

/// <summary>
/// The Auto Farm form of one account: five march cards, one per game march
/// slot, and a roster to pick from. Selection is click-to-place — no drag
/// and drop (which does not work on every platform): clicking one of a
/// card's squares (a hero, the troop, or the optional vehicle) marks it
/// with a coloured box, and clicking a roster row then places that hero or
/// unit into the marked square; clicking another row replaces it. A slider
/// sets how many of the stack march out. The card's live state chip comes
/// from the backend's slot snapshot; a march out can be recalled from its
/// card.
///
/// The rules the game enforces are mirrored here before the plan is sent: a
/// hero leads only one march (a hero claimed by a slot is dimmed for the
/// others — vehicles are exempt). Troop counts are independent per slot; the
/// plan rejects a combined stack total above account ownership. Untouched
/// slots stay empty: the farm simply ignores them.
/// </summary>
public partial class AutoFarmWindow : Window
{
    /// <summary>The vehicle square of a card: 0 is the troop, 1/2 the heroes.</summary>
    private const int VehicleSlot = 3;

    /// <summary>
    /// The square click-to-place is armed on: the card index and which square
    /// of it (0 troop, 1/2 heroes, <see cref="VehicleSlot"/> vehicle), or
    /// <c>-1</c> when nothing is picked. The picked square carries the
    /// coloured box, and the roster row holding its current occupant is boxed
    /// the same way.
    /// </summary>
    private int _pickedSlot = -1;
    private int _pickedSquare;

    private readonly AccountSession? _account;
    private readonly AutoFarmSettings _fallback = new();
    private readonly EventHandler _languageHandler;
    private readonly PropertyChangedEventHandler _accountHandler;
    private readonly List<SlotUi> _slots = [];
    private readonly List<TroopRosterRow> _troopRows = [];
    private bool _building;
    private bool _ready;
    private bool _troopsMode;
    private bool _planSaved;
    private readonly AutoFarmSettings _initialPlan = new();

    public AutoFarmWindow() : this(null)
    {
    }

    public AutoFarmWindow(AccountSession? account)
    {
        _account = account;
        InitializeComponent();
        SnapshotInitialPlan();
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
            // PropertyChanged can be raised off the UI thread; the refresh
            // touches controls, so it must run on the UI thread.
            var propertyName = args.PropertyName;
            if (Dispatcher.UIThread.CheckAccess())
                OnAccountPropertyChanged(propertyName);
            else
                Dispatcher.UIThread.Post(() => OnAccountPropertyChanged(propertyName));
        };
        if (account is not null)
            account.PropertyChanged += _accountHandler;

        _building = true;
        BuildSlots();
        LoadPlan();
        RefreshSlotStates();
        BuildRosterList();
        _building = false;
        _ready = true;
        RefreshTexts();
    }

    private void OnAccountPropertyChanged(string? propertyName)
    {
        switch (propertyName)
        {
            case nameof(AccountSession.HasFarmRoster):
            case nameof(AccountSession.IsConnected):
                UpdatePlanCaption();
                RefreshAllSlots();
                BuildRosterList();
                break;
            case nameof(AccountSession.CastleLevel):
                UpdatePlanCaption();
                RefreshAllSlots();
                BuildRosterList(); // a newly locked slot frees its claim/highlight
                break;
            case nameof(AccountSession.FarmRunning):
                break;
            case nameof(AccountSession.FarmSlotStates):
            case nameof(AccountSession.FarmSlotStatuses):
                RefreshSlotStates();
                break;
        }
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

    /// <summary>Live-plan sanity: no hero planned twice, no stack overcommitted (when the roster is known). Null means OK.</summary>
    private string? ValidateLivePlan()
    {
        var slots = SlotCount();
        var heroOwners = new Dictionary<ulong, int>();
        var troopTotals = new Dictionary<uint, ulong>();
        for (var index = 0; index < slots; index++)
        {
            var slot = Plan.Slots[index];
            if (!SlotParticipates(slot))
                continue;
            foreach (var hero in new[] { slot.Hero1, slot.Hero2 })
            {
                if (hero == 0)
                    continue;
                if (heroOwners.TryGetValue(hero, out var other))
                {
                    return Localizer.Instance.Format("AutoFarmHeroShared",
                        FarmNameBook.Hero(hero) ?? $"#{hero}", other + 1, index + 1);
                }

                heroOwners[hero] = index;
            }

            if (_account?.HasFarmRoster == true)
            {
                troopTotals.TryGetValue(slot.TroopId, out var planned);
                if (ulong.MaxValue - planned < slot.TroopCount)
                    troopTotals[slot.TroopId] = ulong.MaxValue;
                else
                    troopTotals[slot.TroopId] = planned + slot.TroopCount;
            }

            if (_account?.SpecialVehiclesKnown == true &&
                slot.VehicleId != 0 && FarmCatalog.IsSpecialVehicle(slot.VehicleId) &&
                _account.FarmSpecialVehicles.All(vehicle => vehicle.Id != slot.VehicleId))
            {
                return Localizer.Instance["AutoFarmSpecialVehicleNotOwned"];
            }
        }

        if (_account?.HasFarmRoster == true)
        {
            foreach (var (troopId, total) in troopTotals)
            {
                var owned = _account.FarmArmy.FirstOrDefault(row => row.Id == troopId)?.Count ?? 0;
                if (total > owned)
                {
                    return Localizer.Instance.Format("AutoFarmTroopTotalExceeded",
                        FarmNameBook.Troop(troopId) ?? $"#{troopId}",
                        Number(total), Number(owned));
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Edits are draft-only now: this panel just builds the army list, and
    /// nothing is persisted or sent to the backend until the user presses
    /// Save. (The old debounced auto-save remains as a no-op so every edit
    /// site keeps its single call.)
    /// </summary>
    private void ScheduleSave()
    {
    }

    /// <summary>Re-renders the per-slot state chips from the account's latest snapshot.</summary>
    public void RefreshSlotStates() => RefreshAllSlots();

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

    /// <summary>How many marches the game gives this castle level (including the plan's VIP slot).</summary>
    private uint SlotCount() => FarmCatalog.MarchSlots(PlannedCastleLevel(), vipBonus: Plan.VipBonus);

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

    /// <summary>The troop count owned for an independent slot slider.</summary>
    private ulong TroopsStillFree(uint troopId, int excludeSlot)
    {
        var owned = _account?.FarmArmy.FirstOrDefault(row => row.Id == troopId)?.Count ?? 0;
        return FarmArmySelectionPolicy.TroopsStillFree(
            owned, Plan.Slots, SlotCount(), troopId, excludeSlot);
    }

    /// <summary>The approximate troop ceiling for the largest known farm node, never more than the stack still free.</summary>
    private ulong MaximumTroops(int slotIndex)
    {
        var slot = Plan.Slots[slotIndex];
        if (slot.TroopId == 0)
            return 0;
        var perUnit = FarmCatalog.LoadOf(slot.TroopId);
        var free = TroopsStillFree(slot.TroopId, slotIndex);
        if (perUnit == 0)
            return free;
        var estimatedStock = FarmCatalog.ApproximateMaxFarmNodeResourceStock;
        var estimatedTroopLimit = estimatedStock / perUnit
            + (estimatedStock % perUnit == 0 ? 0UL : 1UL);
        return Math.Min(estimatedTroopLimit, free);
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
            Child = new TextBlock
            {
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brush("InkBrush")
            }
        };
        ui.StateText = (TextBlock)ui.StateChip.Child!;

        ui.EnableText = new TextBlock
        {
            Text = Localizer.Instance["SlotEnabledOff"],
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

        // ---- pick squares: two heroes, the troop and the vehicle ----
        ui.Hero1Square = BuildSquare(index, squareKind: 1);
        ui.Hero2Square = BuildSquare(index, squareKind: 2);
        ui.TroopSquare = BuildSquare(index, squareKind: 0);
        ui.VehicleSquare = BuildSquare(index, VehicleSlot);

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
            Foreground = Brush("InkBrush"),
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

        ui.NodeLevelCombo = new ComboBox
        {
            Width = 96,
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        ui.NodeLevelCombo.SelectionChanged += (_, _) => OnNodeLevelChanged(index);
        ui.NodeLevelLabel = new TextBlock
        {
            Text = Localizer.Instance["AutoFarmNodeLevel"],
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        var nodeLevelRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,8,*") };
        nodeLevelRow.Children.Add(ui.NodeLevelLabel);
        Grid.SetColumn(ui.NodeLevelCombo, 2);
        nodeLevelRow.Children.Add(ui.NodeLevelCombo);

        ui.Body = new StackPanel { Spacing = 9 };
        ui.Body.Children.Add(squares);
        ui.Body.Children.Add(nodeLevelRow);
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

    /// <summary>One clickable pick square of a card: a hero (1 or 2), the troop (0), or the vehicle.</summary>
    private Border BuildSquare(int index, int squareKind)
    {
        var square = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(10),
            Background = Brush("SurfaceBrush"),
            BorderBrush = Brush("LineStrongBrush"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Cursor = new Cursor(StandardCursorType.Hand)
        };

        square.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(square).Properties.IsLeftButtonPressed ||
                IsInsideButton(e.Source))
                return;
            // Consumed here: the press must not start a window move drag.
            e.Handled = true;
            PickSquare(index, squareKind);
        };

        return square;
    }

    /// <summary>Whether the press landed on a button inside the square (its clear button keeps its own click).</summary>
    private static bool IsInsideButton(object? source)
    {
        for (var control = source as Control;
             control is not null and not Window;
             control = control.Parent as Control)
        {
            if (control is Button)
                return true;
        }

        return false;
    }

    /// <summary>Arms (or disarms) one square as the click-to-place target and shows the matching roster tab.</summary>
    private void PickSquare(int index, int squareKind)
    {
        if (_pickedSlot == index && _pickedSquare == squareKind)
        {
            _pickedSlot = -1;
            RefreshAllSlots();
            BuildRosterList();
            SetStatus(Localizer.Instance[squareKind is 1 or 2
                ? "AutoFarmPickHeroSquareFirst"
                : "AutoFarmPickTroopSquareFirst"], "info");
            return;
        }

        _pickedSlot = index;
        _pickedSquare = squareKind;
        // Show the list the square eats from: heroes for a hero square, the
        // army stacks/vehicles for the troop and vehicle squares.
        SetListMode(squareKind is not 1 and not 2);
        RefreshAllSlots();
        SetStatus(squareKind switch
        {
            1 or 2 => Localizer.Instance.Format("AutoFarmSquarePickedHero", index + 1, squareKind),
            VehicleSlot => Localizer.Instance.Format("AutoFarmSquarePickedVehicle", index + 1),
            _ => Localizer.Instance.Format("AutoFarmSquarePickedTroop", index + 1)
        }, "info");
    }

    /// <summary>Whether this id is the current occupant of the picked square (its roster row gets the coloured box).</summary>
    private bool IsPickedOccupant(ulong id)
    {
        if (_pickedSlot < 0)
            return false;
        var slot = Plan.Slots[_pickedSlot];
        return _pickedSquare switch
        {
            1 => slot.Hero1 == id,
            2 => slot.Hero2 == id,
            VehicleSlot => slot.VehicleId == id,
            _ => slot.TroopId == id
        };
    }

    /// <summary>Paints the coloured box on the picked square (and the plain border everywhere else).</summary>
    private void ApplySquareBorder(Border square, int index, int squareKind)
    {
        var picked = _pickedSlot == index && _pickedSquare == squareKind;
        square.BorderBrush = Brush(picked ? "AccentBrush" : "LineStrongBrush");
        square.BorderThickness = new Thickness(picked ? 3 : 1);
    }

    private void AssignPicked(int index, int squareKind, ulong id)
    {
        var slot = Plan.Slots[index];
        // Clicking the unit already in the picked square changes nothing
        // (for a troop stack it would also wipe the chosen count).
        var occupant = squareKind switch
        {
            1 => slot.Hero1,
            2 => slot.Hero2,
            VehicleSlot => slot.VehicleId,
            _ => slot.TroopId
        };
        if (occupant == id)
            return;

        if (squareKind is 1 or 2)
        {
            // A hero can lead only one march (and not both seats of it):
            // refuse a pick that would duplicate a participating hero.
            var other = SlotClaimingHero(id);
            var sameSlotOther = squareKind == 1 ? slot.Hero2 : slot.Hero1;
            if (id != 0 && (sameSlotOther == id || (other >= 0 && other != index)))
            {
                SetStatus(Localizer.Instance.Format("AutoFarmHeroShared",
                    FarmNameBook.Hero(id) ?? $"#{id}", (other >= 0 ? other : index) + 1, index + 1), "error");
                return;
            }
        }

        if (squareKind == 1)
            slot.Hero1 = id;
        else if (squareKind == 2)
            slot.Hero2 = id;
        else if (squareKind == VehicleSlot)
        {
            // Nothing rides along unless the user picks a vehicle here: a
            // troop picked for the vehicle square is refused, not converted.
            // Both vehicle kinds belong here — consumable troop vehicles
            // (Type 4) and the permanent special (Custom Hub) vehicles this
            // account owns.
            if (id > uint.MaxValue)
            {
                SetStatus(Localizer.Instance["AutoFarmVehicleOnly"], "warn");
                return;
            }

            if (FarmCatalog.IsSpecialVehicle((uint)id))
            {
                if (_account?.FarmSpecialVehicles.All(vehicle => vehicle.Id != (uint)id) == true)
                {
                    SetStatus(Localizer.Instance["AutoFarmSpecialVehicleNotOwned"], "warn");
                    return;
                }
            }
            else if (!FarmCatalog.IsVehicle((uint)id))
            {
                SetStatus(Localizer.Instance["AutoFarmVehicleOnly"], "warn");
                return;
            }

            slot.VehicleId = (uint)id;
        }
        else
        {
            // A special vehicle is never a troop stack: it belongs on the
            // vehicle square (sent as the march's scalar VehicleId field).
            if (id <= uint.MaxValue && FarmCatalog.IsSpecialVehicle((uint)id))
            {
                SetStatus(Localizer.Instance["AutoFarmVehicleOnly"], "warn");
                return;
            }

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
        var locked = index >= SlotCount();
        // A picked square on a slot that just turned off (or locked) is no
        // longer a target: drop the pick so the roster boxes stay honest.
        if (_pickedSlot == index && (locked || !slot.Enabled))
            _pickedSlot = -1;

        FillSquare(ui.Hero1Square, slot.Hero1, hero: true, squareKind: 1, index);
        FillSquare(ui.Hero2Square, slot.Hero2, hero: true, squareKind: 2, index);
        FillSquare(ui.TroopSquare, slot.TroopId, hero: false, squareKind: 0, index);
        // The optional vehicle: empty until the user picks one from the roster.
        FillSquare(ui.VehicleSquare!, slot.VehicleId, hero: false, squareKind: VehicleSlot, index,
            onClear: () => slot.VehicleId = 0);
        ApplySquareBorder(ui.Hero1Square, index, 1);
        ApplySquareBorder(ui.Hero2Square, index, 2);
        ApplySquareBorder(ui.TroopSquare, index, 0);
        ApplySquareBorder(ui.VehicleSquare!, index, VehicleSlot);
        ToolTip.SetTip(ui.Hero1Square, Localizer.Instance["AutoFarmHeroSquareTip"]);
        ToolTip.SetTip(ui.Hero2Square, Localizer.Instance["AutoFarmHeroSquareTip"]);
        ToolTip.SetTip(ui.TroopSquare, Localizer.Instance["AutoFarmTroopSquareTip"]);
        ToolTip.SetTip(ui.VehicleSquare!, Localizer.Instance["AutoFarmVehicleSquareTip"]);

        // The slider range: what this march can still carry of the chosen
        // stack. Refreshing a card must NEVER mutate the plan: while the
        // roster is unknown (offline / not loaded yet) the free count is 0,
        // and clamping the plan to it silently zeroed every saved count.
        var maximum = Math.Min(MaximumTroops(index), uint.MaxValue);
        if (slot.TroopId == 0)
        {
            ui.Slider!.Maximum = 0;
            ui.Slider.IsEnabled = false;
            ui.CountText!.Text = "×0";
        }
        else
        {
            if (_account?.HasFarmRoster != true)
            {
                // No roster yet: use the approximate farm-node stock divided
                // by unit load. The saved count itself must always be reachable.
                var perUnit = FarmCatalog.LoadOf(slot.TroopId);
                var estimatedStock = FarmCatalog.ApproximateMaxFarmNodeResourceStock;
                var capacityLimit = perUnit > 0
                    ? Math.Min(estimatedStock / perUnit
                        + (estimatedStock % perUnit == 0 ? 0UL : 1UL), (ulong)uint.MaxValue)
                    : (ulong)uint.MaxValue;
                maximum = Math.Min(Math.Max(capacityLimit, slot.TroopCount), (ulong)uint.MaxValue);
                if (maximum < slot.TroopCount)
                    maximum = (ulong)uint.MaxValue;
            }
            else
            {
                maximum = Math.Min(maximum, TroopsStillFree(slot.TroopId, index));
            }

            ui.Slider!.Maximum = maximum;
            ui.Slider.IsEnabled = maximum > 0 || _account?.HasFarmRoster != true;
            _building = true;
            try
            {
                ui.Slider.Value = Math.Min(slot.TroopCount, maximum);
            }
            finally
            {
                _building = false;
            }

            ui.CountText.Text = $"×{Number(slot.TroopCount)}";
        }

        foreach (var (type, pick) in ui.Resources)
            pick.IsChecked = slot.Resource == type;

        RefreshNodeLevelCombo(index);

        ui.Lock.Text = locked
            ? Localizer.Instance.Format("AutoFarmSlotLocked", FarmCatalog.CastleForSlots((uint)index + 1))
            : string.Empty;
        ui.Enable!.IsEnabled = !locked;
        ui.Body!.IsEnabled = slot.Enabled && !locked;
        ui.EnableText!.Text = Localizer.Instance[slot.Enabled ? "SlotEnabledOn" : "SlotEnabledOff"];
        ui.Enable.Classes.Set("active", slot.Enabled);
        ui.Card!.Opacity = slot.Enabled && !locked ? 1.0 : 0.6;

        RefreshSummary(index);
    }

    private void FillSquare(Border square, ulong id, bool hero, int squareKind, int index, Action? onClear = null)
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

        var picture = hero
            ? Portraits.Hero(id)
            : id <= uint.MaxValue && FarmCatalog.IsSpecialVehicle((uint)id)
                ? Portraits.Vehicle((uint)id)
                : Portraits.Troop((uint)id);
        var fallbackName = hero
            ? FarmNameBook.Hero(id) ?? $"#{id}"
            : id <= uint.MaxValue && FarmCatalog.IsSpecialVehicle((uint)id)
                ? FarmCatalog.SpecialVehicleName((uint)id) ?? $"#{id}"
                : FarmNameBook.Troop((uint)id) ?? $"#{id}";
        Control content = picture is not null
            ? new Image { Source = picture, Width = 48, Height = 48 }
            : new TextBlock
            {
                Text = fallbackName,
                FontSize = 9,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Foreground = Brush("InkBrush"),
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
            else if (squareKind == 1)
                slot.Hero1 = 0;
            else if (squareKind == 2)
                slot.Hero2 = 0;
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

    // ---- the roster to pick from -------------------------------------------

    private void HeroesTab_Click(object? sender, RoutedEventArgs e) => SetListMode(false);

    private void TroopsTab_Click(object? sender, RoutedEventArgs e) => SetListMode(true);

    private void SetListMode(bool troops)
    {
        _troopsMode = troops;
        HeroesTab!.Classes.Set("active", !troops);
        TroopsTab!.Classes.Set("active", troops);
        BuildRosterList();
    }

    /// <summary>Rebuilds the clickable roster list (heroes or troops).</summary>
    private void BuildRosterList()
    {
        if (RosterList is null)
            return;
        RosterList.Children.Clear();
        _troopRows.Clear();
        HeroesTab!.Content = Localizer.Instance["AutoFarmHeroesTab"];
        TroopsTab!.Content = Localizer.Instance["AutoFarmTroopsTab"];

        if (_troopsMode)
        {
            foreach (var troop in _account?.FarmArmy ?? [])
            {
                var row = BuildTroopRow(troop.Id, troop.Count, troop.Line);
                _troopRows.Add(row);
                RosterList.Children.Add(row.Root);
            }

            // Last in the list: the permanent special (Custom Hub) vehicles.
            // They are not stacks — the same vehicle can ride in every march —
            // so they belong on the vehicle square exactly like troop vehicles.
            if (_account?.SpecialVehiclesKnown == true)
            {
                RosterList.Children.Add(new TextBlock
                {
                    Text = Localizer.Instance["AutoFarmSpecialVehicles"],
                    FontSize = 11,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brush("MutedStrongBrush"),
                    Margin = new Thickness(2, 10, 0, 2)
                });
                if (_account.FarmSpecialVehicles.Count == 0)
                {
                    var noneText = new TextBlock
                    {
                        Text = Localizer.Instance["AutoFarmNone"],
                        Margin = new Thickness(2, 0, 0, 0)
                    };
                    noneText.Classes.Add("caption");
                    RosterList.Children.Add(noneText);
                }

                foreach (var vehicle in _account.FarmSpecialVehicles)
                    RosterList.Children.Add(BuildSpecialVehicleRow(vehicle.Id, vehicle.Line));
            }
        }
        else
        {
            foreach (var hero in _account?.FarmHeroes ?? [])
                RosterList.Children.Add(BuildHeroRow(hero.Id, hero.Line));
        }
    }

    private Control BuildHeroRow(ulong heroId, string line)
    {
        // The hero already sitting in the picked square gets the coloured
        // box; a hero claimed by any other participating slot stays dimmed.
        var occupant = IsPickedOccupant(heroId);
        var claimedBy = SlotClaimingHero(heroId);
        var row = BuildRosterRow(Portraits.Hero(heroId), line,
            occupant || claimedBy < 0
                ? null
                : Localizer.Instance.Format("AutoFarmHeroClaimed", claimedBy + 1),
            occupant || claimedBy < 0 ? 1.0 : 0.35, occupant, out _, out _);
        AttachRowClick(row, heroRow: true, heroId);
        return row;
    }

    private Control BuildSpecialVehicleRow(uint vehicleId, string line)
    {
        var occupant = IsPickedOccupant(vehicleId);
        var row = BuildRosterRow(Portraits.Vehicle(vehicleId),
            $"{line} · {Localizer.Instance["AutoFarmSpecialVehicleNote"]}",
            null, 1.0, occupant, out _, out _);
        AttachRowClick(row, heroRow: false, vehicleId, ignoreStackFree: true);
        return row;
    }

    private TroopRosterRow BuildTroopRow(uint troopId, ulong owned, string line)
    {
        var free = TroopsStillFree(troopId, -1);
        var occupant = IsPickedOccupant(troopId);
        var row = BuildRosterRow(Portraits.Troop(troopId), $"{line} · {Number(free)}/{Number(owned)}",
            occupant || free > 0 ? null : Localizer.Instance["AutoFarmStackSpent"],
            occupant || free > 0 ? 1.0 : 0.35, occupant, out var detailText, out var noteText, keepNote: true);
        AttachRowClick(row, heroRow: false, troopId);
        return new TroopRosterRow(troopId, owned, line, (Border)row, detailText, noteText!);
    }

    private Control BuildRosterRow(IImage? picture, string line, string? note, double opacity, bool selected,
        out TextBlock detailText, out TextBlock? noteText, bool keepNote = false)
    {
        var row = new Border
        {
            Background = Brush("SurfaceBrush"),
            BorderBrush = Brush(selected ? "AccentBrush" : "LineBrush"),
            BorderThickness = new Thickness(selected ? 3 : 1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 6),
            Opacity = opacity,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        var panel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("38,8,*")
        };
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
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Brush("InkBrush")
                }
            });
        }

        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(text, 2);
        detailText = new TextBlock
        {
            Text = line,
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("InkBrush")
        };
        text.Children.Add(detailText);
        noteText = null;
        if (note is not null || keepNote)
        {
            noteText = new TextBlock
            {
                Text = note ?? string.Empty,
                IsVisible = note is not null,
                FontSize = 9,
                Foreground = Brush("WarnBrush"),
                TextWrapping = TextWrapping.Wrap
            };
            text.Children.Add(noteText);
        }

        panel.Children.Add(text);
        row.Child = panel;
        return row;
    }

    /// <summary>Click-to-place wiring of one roster row: a plain press places the row's unit into the picked square.</summary>
    private void AttachRowClick(Control row, bool heroRow, ulong id, bool ignoreStackFree = false)
    {
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                return;
            // Consumed here: the press must not start a window move drag.
            e.Handled = true;
            OnRosterRowClicked(heroRow, id, ignoreStackFree);
        };
    }

    private void OnRosterRowClicked(bool heroRow, ulong id, bool ignoreStackFree)
    {
        var hintKey = heroRow ? "AutoFarmPickHeroSquareFirst" : "AutoFarmPickTroopSquareFirst";
        if (_pickedSlot < 0)
        {
            SetStatus(Localizer.Instance[hintKey], "warn");
            return;
        }

        // Heroes only fit hero squares; stacks/vehicles fit the troop and
        // vehicle squares (the assignment itself validates which is which).
        if (heroRow != (_pickedSquare is 1 or 2))
        {
            SetStatus(Localizer.Instance[hintKey], "warn");
            return;
        }

        if (IsPickedOccupant(id))
            return; // already in the picked square; clicking another row replaces it

        if (!heroRow && !ignoreStackFree && TroopsStillFree((uint)id, _pickedSlot) == 0)
        {
            SetStatus(Localizer.Instance["AutoFarmStackSpent"], "warn");
            return;
        }

        AssignPicked(_pickedSlot, _pickedSquare, id);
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
        RefreshTroopRows();

        ScheduleSave();
    }

    private void RefreshTroopRows()
    {
        if (!_troopsMode)
            return;

        foreach (var troop in _troopRows)
        {
            var free = TroopsStillFree(troop.Id, -1);
            var occupant = IsPickedOccupant(troop.Id);
            troop.DetailText.Text = $"{troop.Line} · {Number(free)}/{Number(troop.Owned)}";
            troop.NoteText.IsVisible = free == 0 && !occupant;
            troop.Root.Opacity = occupant || free > 0 ? 1.0 : 0.35;
        }
    }

    // Level 0 means automatic search; each other value is sent as SearchLevel.
    private void RefreshNodeLevelCombo(int index)
    {
        var slot = Plan.Slots[index];
        var maxLevel = FarmCatalog.MaxNodeLevel(slot.Resource);
        if (maxLevel == 0)
            maxLevel = 7;

        _building = true;
        try
        {
            var ui = _slots[index];
            ui.NodeLevelCombo.Items.Clear();
            ui.NodeLevelCombo.Items.Add(new ComboBoxItem
            {
                Content = Localizer.Instance["AutoFarmNodeLevelAuto"],
                Tag = 0u
            });
            for (uint level = 1; level <= maxLevel; level++)
            {
                ui.NodeLevelCombo.Items.Add(new ComboBoxItem
                {
                    Content = level.ToString(CultureInfo.InvariantCulture),
                    Tag = level
                });
            }

            var selected = Math.Clamp(slot.NodeLevel, 0, maxLevel);
            ui.NodeLevelCombo.SelectedIndex = selected == 0
                ? 0
                : (int)selected;
        }
        finally
        {
            _building = false;
        }
    }

    private void OnNodeLevelChanged(int index)
    {
        if (_building || _slots.Count <= index)
            return;
        if (_slots[index].NodeLevelCombo.SelectedItem is ComboBoxItem item && item.Tag is uint level)
        {
            Plan.Slots[index].NodeLevel = level;
            ScheduleSave();
        }
    }

    private void PickResource(int index, uint resource)
    {
        var slot = Plan.Slots[index];
        slot.Resource = resource;
        if (slot.NodeLevel > FarmCatalog.MaxNodeLevel(resource))
            slot.NodeLevel = 0;
        foreach (var (type, pick) in _slots[index].Resources)
            pick.IsChecked = type == resource;
        RefreshNodeLevelCombo(index);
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
        if (!slot.Enabled)
        {
            // Re-arming a slot must not save a plan the backend will reject
            // wholesale (a hero another participating slot already leads).
            var wasEnabled = slot.Enabled;
            slot.Enabled = true;
            var error = ValidateLivePlan();
            slot.Enabled = wasEnabled;
            if (error is not null)
            {
                SetStatus(error, "error");
                RefreshCard(index);
                return;
            }
        }

        slot.Enabled = !slot.Enabled;

        RefreshCard(index);
        RefreshAllSlots(); // other cards' ranges/claims changed with this toggle
        RefreshStateLine(index);
        BuildRosterList(); // the freed or claimed heroes/troops change the dimming
        ScheduleSave(); // draft only — persistence happens on the Save button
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
        var load128 = (UInt128)slot.TroopCount * FarmCatalog.LoadOf(slot.TroopId) +
                      (slot.VehicleId != 0 && slot.VehicleId != slot.TroopId
                          ? FarmCatalog.LoadOf(slot.VehicleId)
                          : 0);
        var load = load128 > ulong.MaxValue ? ulong.MaxValue : (ulong)load128;

        var summary = Localizer.Instance.Format("AutoFarmSlotSummary",
            Number(load), 100, Number(load));
        if (slot.TroopId != 0 && TroopsStillFree(slot.TroopId, index) == 0 && slot.TroopCount > 0)
            summary += " · " + Localizer.Instance["AutoFarmStackSpent"];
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
                PlannedCastleLevel(), SlotCount())
            : Localizer.Instance["AutoFarmNoCatalog"];
    }

    // Cancel/Escape restores this snapshot; Save explicitly keeps the draft.
    private void SnapshotInitialPlan()
    {
        CopyAutoFarmSettings(Plan, _initialPlan);
    }

    private static void CopyAutoFarmSettings(AutoFarmSettings source, AutoFarmSettings target)
    {
        target.Enabled = source.Enabled;
        target.CastleLevel = source.CastleLevel;
        target.VipBonus = source.VipBonus;
        target.HumanSimulate = source.HumanSimulate;
        target.DeveloperMode = source.DeveloperMode;
        target.AutoDisconnectNextFarm = source.AutoDisconnectNextFarm;
        for (var index = 0; index < target.Slots.Count && index < source.Slots.Count; index++)
        {
            var from = source.Slots[index];
            var to = target.Slots[index];
            to.Enabled = from.Enabled;
            to.Resource = from.Resource;
            to.NodeLevel = from.NodeLevel;
            to.Hero1 = from.Hero1;
            to.Hero2 = from.Hero2;
            to.VehicleId = from.VehicleId;
            to.TroopId = from.TroopId;
            to.TroopCount = from.TroopCount;
            to.TargetPercent = from.TargetPercent;
        }
    }

    private void LoadPlan()
    {
        var plan = Plan;
        // Normalize a stored percent into an absolute count once, so the
        // panel and the dispatched plan always agree on the troop count.
        foreach (var slot in plan.Slots)
        {
            var percent = (ulong)Math.Clamp(slot.TargetPercent, 10, 100);
            if (percent < 100 && slot.TroopCount > 0)
            {
                slot.TroopCount = slot.TroopCount / 100 * percent +
                                  (slot.TroopCount % 100 * percent + 99) / 100;
            }

            slot.TargetPercent = 100;
        }

        UpdatePlanCaption();
    }

    private void RefreshTexts()
    {
        RefreshSaveButton();
        UpdatePlanCaption();
        HeroesTab!.Content = Localizer.Instance["AutoFarmHeroesTab"];
        TroopsTab!.Content = Localizer.Instance["AutoFarmTroopsTab"];
        // The corner switches: set the flags silently (_building keeps the
        // handlers from re-saving what the plan already says).
        _building = true;
        HumanSimCheck!.Content = Localizer.Instance["AutoFarmHumanSimulate"];
        DevModeCheck!.Content = Localizer.Instance["AutoFarmDeveloperMode"];
        AutoDisconnectCheck!.Content = Localizer.Instance["AutoFarmAutoDisconnect"];
        VipBonusCheck!.Content = Localizer.Instance["AutoFarmVip"];
        HumanSimCheck.IsChecked = Plan.HumanSimulate;
        DevModeCheck.IsChecked = Plan.DeveloperMode;
        AutoDisconnectCheck.IsChecked = Plan.AutoDisconnectNextFarm;
        VipBonusCheck.IsChecked = Plan.VipBonus;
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

    private void RefreshSaveButton()
    {
        SaveButton!.Content = Localizer.Instance["AutoFarmSave"];
        SaveButton.Classes.Set("active", false);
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

    /// <summary>VIP 6+ bonus march slot: counts one extra march slot (parity with the WPF window).</summary>
    private void VipChanged(object? sender, RoutedEventArgs e)
    {
        if (_building)
            return;
        Plan.VipBonus = VipBonusCheck.IsChecked == true;
        RefreshAllSlots();
        ScheduleSave();
    }

    /// <summary>Auto Disconnect For Next Farm: sleep the account while its marches gather.</summary>
    private void AutoDisconnectChanged(object? sender, RoutedEventArgs e)
    {
        if (_building)
            return;
        Plan.AutoDisconnectNextFarm = AutoDisconnectCheck.IsChecked == true;
        ScheduleSave();
    }

    /// <summary>Whether the cards show the calm "Gathering" chips instead of the live machinery.</summary>
    private bool CalmMode => Plan.Enabled && !Plan.DeveloperMode;

    // ---- the one button ----------------------------------------------------

    /// <summary>
    /// Save: validate the drafted army list and persist it as this
    /// account's saved list (the green card chip). Saving never starts the
    /// farm by itself — the toolbar Start AutoFarm toggle does that, with
    /// exactly this saved list, whenever the user flips it.
    /// </summary>
    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (!FarmCatalog.IsLoaded)
        {
            SetStatus(Localizer.Instance["AutoFarmNoCatalog"], "error");
            return;
        }

        if (_account is { IsConnected: true } connected &&
            (connected.FarmHeroes.Count == 0 || connected.FarmArmy.Count == 0))
        {
            SetStatus(Localizer.Instance["AutoFarmNeedRoster"], "error");
            return;
        }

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

        // The saved list preserves the user's ON/OFF state. Starting or
        // stopping remains the toolbar toggle's responsibility.
        var args = new AutoFarmPlanSavedEventArgs();
        PlanSaved?.Invoke(this, args);
        _planSaved = args.ResultLevel != "error";
        FarmStateRequested?.Invoke(); // the chips must show the fresh truth
        if (args.ResultMessage is { Length: > 0 })
            SetStatus(args.ResultMessage, args.ResultLevel);
        else
            SetStatus(Localizer.Instance["AutoFarmSavedTemplate"], "success");
        RefreshSaveButton();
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
        if (!_planSaved && _account is not null)
            CopyAutoFarmSettings(_initialPlan, _account.AutoFarm);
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
        public TextBlock NodeLevelLabel = null!;
        public ComboBox NodeLevelCombo = null!;
    }

    private sealed record TroopRosterRow(
        uint Id,
        ulong Owned,
        string Line,
        Border Root,
        TextBlock DetailText,
        TextBlock NoteText);
}
