using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Headless;
using Avalonia.VisualTree;
using System.IO;
using System.Text.Json;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Updates;
using FesticalDoomsday.Client.Views;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Tests;

[Collection("UiTests")]
public class AvaloniaWindowSmokeTests
{

    [Fact]
    public void AccountStatsWindow_RendersGatherAndGrowthFigures()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            Localizer.Instance.SetLanguage(false);
            var account = new AccountSession("account.json");
            var window = new AccountStatsWindow(account);
            window.Show();
            try
            {
                using var document = JsonDocument.Parse("""
                    {
                      "known": true,
                      "connected_since": "2026-12-07T18:41:46.6223301Z",
                      "duration_seconds": 427,
                      "baseline_might": 1000, "current_might": 1250,
                      "baseline_food": 5000, "current_food": 5300,
                      "baseline_wood": 100, "current_wood": 100,
                      "baseline_steel": 700, "current_steel": 700,
                      "baseline_oil": 90, "current_oil": 90,
                      "gathered_food": 300, "gathered_wood": 0,
                      "gathered_steel": 0, "gathered_oil": 0,
                      "gather_marches": 1,
                      "recent_gathers": [
                        { "t": "2026-12-07T18:45:56.3879776Z", "sub_type": 3, "amount": 15202, "x": 3963000, "y": 4437000, "slot": 0 }
                      ],
                      "power_samples": [
                        { "t": "2026-12-07T18:41:46.6223301Z", "might": 1000, "delta": 0 },
                        { "t": "2026-12-07T18:45:00Z", "might": 1250, "delta": 250 }
                      ],
                      "upgrades": [
                        { "t": "2026-12-07T18:44:00Z", "building_type": 1001, "building_name": "Research Lab", "from_level": 11, "level": 12 }
                      ],
                      "research_upgrades": [
                        { "t": "2026-12-07T18:46:00Z", "tech_id": 5001, "tech_name": "Steel Cutting Tech", "from_level": 0, "level": 1 }
                      ],
                      "hero_upgrades": [
                        { "t": "2026-12-07T18:47:00Z", "hero_id": 1094, "hero_name": "Sara Vandermeer", "from_level": 9, "level": 10 }
                      ],
                      "alliance_fort_claim_count": 1,
                      "alliance_fort_resources": [
                        { "res_type": 1, "sub_type": 3, "amount": 25000 },
                        { "res_type": 1, "sub_type": 4, "amount": 1000 }
                      ],
                      "alliance_fort_claims": [
                        { "t": "2026-12-07T18:48:00Z", "resources": [
                          { "res_type": 1, "sub_type": 3, "amount": 25000 },
                          { "res_type": 1, "sub_type": 4, "amount": 1000 }
                        ] }
                      ],
                      "alliance_tech_donations": [
                        { "t": "2026-12-07T18:49:00Z", "tech_id": 25001, "tech_name": "Sustained Battle", "level": 1, "is_skill": false, "count": 4 }
                      ]
                    }
                    """);
                window.ApplyStats(document.RootElement);

                var texts = window.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Select(block => block.Text ?? string.Empty)
                    .ToList();
                Assert.Contains(texts, text => text.Contains("15,202")); // gathered amount in the list
                Assert.Contains(texts, text => text.Contains("+25.0%")); // power growth
                Assert.Contains(texts, text => text.Contains("Research Lab")); // upgraded building by name
                Assert.Contains(texts, text => text.Contains("11 → 12"));
                Assert.Contains(texts, text => text.Contains("Steel Cutting Tech")); // research upgrade
                Assert.Contains(texts, text => text.Contains("Sara Vandermeer"));    // hero upgrade
                Assert.Contains(texts, text => text.Contains("From Alliance Fort"));
                Assert.Contains(texts, text => text.Contains("25,000"));
                Assert.Contains(texts, text => text.Contains("Alliance Fort claims"));
                Assert.Contains(texts, text => text.Contains("Last Alliance Technology donations"));
                Assert.Contains(texts, text => text.Contains("Sustained Battle"));
                Assert.Contains(texts, text => text.Contains("4 donation(s)"));
            }
            finally
            {
                Localizer.Instance.SetLanguage(false);
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void BagWindow_ConstructsAndSwitchesLanguage()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            var account = new AccountSession("account.json");
            var window = new BagWindow(account);
            window.Show();
            try
            {
                Assert.Equal(Localizer.Instance["BagWindowTitle"], window.Title);
                Localizer.Instance.SetLanguage(true);
                Assert.Equal(Localizer.Instance["BagWindowTitle"], window.Title);
            }
            finally
            {
                Localizer.Instance.SetLanguage(false);
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void InventoryWindow_ConstructsAndLocalizesIdentity()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            var account = new AccountSession("account.json");
            var window = new InventoryWindow(account);
            window.Show();
            try
            {
                Assert.Equal(Localizer.Instance["BagTitle"], window.Title);
                Localizer.Instance.SetLanguage(true);
                Assert.Equal(Localizer.Instance["BagTitle"], window.Title);
            }
            finally
            {
                Localizer.Instance.SetLanguage(false);
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void ConfirmDialog_ConstructsWithAccessibleActions()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            var window = ConfirmDialog.Create(
                "Confirm action",
                "Continue?",
                "Proceed",
                "Cancel");
            window.Show();

            Assert.False(string.IsNullOrWhiteSpace(window.Title));
            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public void UpdateOpcodesWindow_ConstructsWithAdvancedDumpInput()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var window = new UpdateOpcodesWindow(new OpcodeUpdateSettingsStore(
                    Path.Combine(directory, "settings.json")));
                window.Show();

                Assert.Equal("Update Client", window.Title);
                Assert.NotNull(window.FindControl<TextBox>("GamePathTextBox"));
                Assert.Null(window.FindControl<TextBox>("DumpPathTextBox"));
                Assert.NotNull(window.FindControl<Button>("UpdateButton"));
                window.Close();
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void TransportWindow_ValidatesAmountAndSendCallback()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            var account = new AccountSession("account.json")
            {
                IsConnected = true
            };
            var sent = false;
            ulong sentAmount = 0;
            ulong sentTarget = 0;
            var window = new TransportWindow(
                account,
                (_, _) => { },
                (_, target, _, amount) =>
                {
                    sent = true;
                    sentTarget = target;
                    sentAmount = amount;
                });
            window.Show();

            window.ApplyInfo(new TransportSnapshot
            {
                Known = true,
                Connected = true,
                Level = 20,
                Food = 5000,
                Wood = 3000,
                Steel = 2000,
                Oil = 1000,
                PerSend = 100,
                DailySupply = 500,
                TaxPermille = 80
            });
            window.TargetBox.Text = "12345";
            window.AmountBox.Text = "100";

            Assert.True(window.SendButton.IsEnabled);
            window.SendButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(sent);
            Assert.Equal(12345UL, sentTarget);
            Assert.Equal(100UL, sentAmount);

            window.AmountBox.Text = "not-a-number";
            Assert.False(window.SendButton.IsEnabled);
            window.ApplySnapshotMissing();
            Assert.False(window.SendButton.IsEnabled);

            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public void TransportWindow_SuccessResultSubtractsResourcesAndResetsAmount()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            var account = new AccountSession("account.json")
            {
                IsConnected = true
            };
            var window = new TransportWindow(account);
            window.Show();
            window.ApplyInfo(new TransportSnapshot
            {
                Known = true,
                Connected = true,
                Level = 10,
                Food = 500,
                PerSend = 100,
                DailySupply = 300
            });

            window.TargetBox.Text = "42";
            window.AmountBox.Text = "80";
            window.ApplyResult(new TransportReport
            {
                Success = true,
                Amount = 80,
                SubType = Protocol.FoodSubType,
                TargetId = 42,
                TargetName = "Test Castle"
            });

            Assert.Equal("420", window.FoodValue.Text);
            Assert.Equal("0", window.AmountBox.Text);
            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public void AutoFarmWindow_PreservesPlanWhileLanguageChanges()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            var account = new AccountSession("account.json");
            account.AutoFarm.HumanSimulate = true;
            account.AutoFarm.DeveloperMode = true;
            account.AutoFarm.Slots[0].TroopCount = 250;

            var window = new AutoFarmWindow(account);
            window.Show();

            Assert.True(window.HumanSimCheck.IsChecked);
            Assert.True(window.DevModeCheck.IsChecked);

            Localizer.Instance.SetLanguage(true);
            Assert.True(window.HumanSimCheck.IsChecked);
            Assert.Equal(250UL, account.AutoFarm.Slots[0].TroopCount);
            Localizer.Instance.SetLanguage(false);

            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public void AutoCollectRewardsWindow_ApplyReportsCheckboxState()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            Localizer.Instance.SetLanguage(false);
            var window = new AutoCollectRewardsWindow(initialEnabled: true);
            window.Show();
            try
            {
                var giftCheck = window.FindControl<CheckBox>("GiftCollectCheck");
                var apply = window.FindControl<Button>("ApplyButton");
                Assert.NotNull(giftCheck);
                Assert.NotNull(apply);
                Assert.True(giftCheck!.IsChecked);

                bool? applied = null;
                window.ApplyRequested += enabled => applied = enabled;
                giftCheck.IsChecked = false;
                apply!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(applied!.Value);
            }
            finally
            {
                Localizer.Instance.SetLanguage(false);
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void AllianceTechnologyWindow_ApplyReportsCheckboxState()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            Localizer.Instance.SetLanguage(false);
            var window = new AllianceTechnologyWindow(initialEnabled: true);
            window.Show();
            try
            {
                var techCheck = window.FindControl<CheckBox>("AllianceTechCheck");
                var apply = window.FindControl<Button>("ApplyButton");
                var status = window.FindControl<TextBlock>("StatusText");
                Assert.NotNull(techCheck);
                Assert.NotNull(apply);
                Assert.NotNull(status);
                Assert.True(techCheck!.IsChecked);

                using var statusDocument = JsonDocument.Parse("""
                    {"known":true,"guild_id":101,"guild_name":"[ABC]One",
                     "marked_id":24001,"marked_name":"Resource Reaping",
                     "chances_left":3,"techs":[{"id":24001,"name":"Resource Reaping",
                     "level":0,"max_level":5,"progress":125000,"required":400000,
                     "remaining":275000,"affordable_chances_to_fill":1,
                     "can_donate":true,"blocked_reason":"ready"},
                     {"id":24002,"name":"Effective Deployment","level":null,"max_level":10,
                     "progress":null,"required":null,"remaining":null,
                     "affordable_chances_to_fill":null,"can_donate":false,
                     "blocked_reason":"missing_level_state"}]}
                    """);
                window.ApplyStatus("account.json", "Test account", statusDocument.RootElement);
                window.ApplyStatus("account-2.json", "Second account", statusDocument.RootElement);
                using var secondAlliance = JsonDocument.Parse("""
                    {"known":true,"guild_id":202,"guild_name":"[XYZ]Two",
                     "marked_id":24002,"marked_name":"Effective Deployment",
                     "chances_left":4,"techs":[{"id":24002,"name":"Effective Deployment",
                     "level":0,"max_level":10,"progress":1000,"required":400000,
                     "remaining":399000,"affordable_chances_to_fill":1,
                     "can_donate":true,"blocked_reason":"ready"}]}
                    """);
                window.ApplyStatus("account-3.json", "Third account", secondAlliance.RootElement);
                Assert.Contains("Resource Reaping", status!.Text);
                Assert.Contains("125,000/400,000", status.Text);
                Assert.Contains("progress unavailable", status.Text);
                Assert.Contains("level data unavailable", status.Text);
                Assert.Contains("[ABC]One · 2 accounts", status.Text);
                Assert.Contains("[XYZ]Two · 1 accounts", status.Text);

                bool? applied = null;
                window.ApplyRequested += enabled => applied = enabled;
                techCheck.IsChecked = false;
                apply!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(applied!.Value);
            }
            finally
            {
                Localizer.Instance.SetLanguage(false);
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void GrowUpWindow_StartStopFlowAndCityCheckbox()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            Localizer.Instance.SetLanguage(false);
            var account = new AccountSession("account.json");
            var window = new GrowUpWindow(account);
            window.Show();
            try
            {
                var city = window.FindControl<CheckBox>("CityCheck");
                var useBagResources = window.FindControl<CheckBox>("UseBagResourcesCheck");
                var start = window.FindControl<Button>("StartButton");
                var buff = window.FindControl<TextBlock>("BuffText");
                Assert.NotNull(city);
                Assert.NotNull(useBagResources);
                Assert.NotNull(start);
                Assert.NotNull(buff);
                Assert.True(city!.IsChecked);
                Assert.False(useBagResources!.IsChecked);
                Assert.Equal("Start", start!.Content);

                AccountSession? started = null;
                bool? startedCity = null;
                bool? startedResearch = null;
                bool? startedHeroes = null;
                bool? startedUseBagResources = null;
                AccountSession? stopped = null;
                window.StartRequested += (startedAccount, cityTarget, researchTarget, heroesTarget, useBagTarget) =>
                {
                    started = startedAccount;
                    startedCity = cityTarget;
                    startedResearch = researchTarget;
                    startedHeroes = heroesTarget;
                    startedUseBagResources = useBagTarget;
                };
                window.StopRequested += stoppedAccount => stopped = stoppedAccount;

                useBagResources.IsChecked = true;
                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(account, started);
                Assert.True(startedCity);
                Assert.True(startedResearch);
                Assert.True(startedHeroes);
                Assert.True(startedUseBagResources);

                window.ApplyState(true, "upgrading",
                    "Upgrading Headquarters to level 2.", 77, 5.0, 180,
                    buildingType: 1000, level: 2, fromLevel: 1, buildingName: "Headquarters");
                Assert.Equal("Stop", start.Content);
                Assert.False(city.IsEnabled);
                Assert.False(useBagResources.IsEnabled);
                Assert.True(buff!.IsVisible);
                Assert.Contains("77", buff.Text);

                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(account, stopped);

                window.ApplyState(false, "stopped", "GrowUP stopped.", 0, 0, 0);
                Assert.Equal("Start", start.Content);
                Assert.True(city.IsEnabled);
                Assert.True(useBagResources.IsEnabled);
            }
            finally
            {
                Localizer.Instance.SetLanguage(false);
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void GrowUpWindow_ShowsWorkersQueueCountdownAndSavedUpgradeCost()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            Localizer.Instance.SetLanguage(false);
            var account = new AccountSession("account.json");
            var window = new GrowUpWindow(account);
            window.Show();
            try
            {
                using var stats = JsonDocument.Parse("""
                    {
                      "known": false,
                      "city_upgrade_history_known": true,
                      "city_upgrade_history": [
                        {
                          "t": "2026-12-07T18:44:00Z",
                          "building_instance_id": 100,
                          "building_type": 1000,
                          "building_name": "Headquarters",
                          "from_level": 5,
                          "level": 6,
                          "cost_known": true,
                          "cost_source": "server",
                          "resources": [
                            { "type": 1, "id": 3, "name": "Food", "amount": 1200 },
                            { "type": 1, "id": 4, "name": "Wood", "amount": 300 }
                          ]
                        }
                      ]
                    }
                    """);
                window.ApplyStats(stats.RootElement);

                var endTime = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600;
                using var queue = JsonDocument.Parse($$"""
                    {
                      "connected": true,
                      "city_known": true,
                      "known": true,
                      "worker_count": 2,
                      "active_count": 1,
                      "idle_count": 1,
                      "works": [
                        {
                          "worker": 1,
                          "work_id": 12,
                          "building_id": 100,
                          "building_type": 1000,
                          "building_name": "Headquarters",
                          "building_level": 5,
                          "end_time": {{endTime}}
                        }
                      ]
                    }
                    """);
                window.ApplyQueueState(queue.RootElement);

                var workers = window.FindControl<TextBlock>("WorkersText");
                var queueText = window.FindControl<TextBlock>("QueueText");
                var history = window.FindControl<TextBlock>("HistoryText");
                Assert.NotNull(workers);
                Assert.NotNull(queueText);
                Assert.NotNull(history);
                Assert.Contains("2 total", workers!.Text);
                Assert.Contains("1 working", workers.Text);
                Assert.Contains("1 idle", workers.Text);
                Assert.Contains("Worker 1/2", queueText!.Text);
                Assert.Contains("Headquarters", queueText.Text);
                Assert.Contains("current level 5", queueText.Text);
                Assert.Contains("m", queueText.Text);
                Assert.Contains("5 → 6", history!.Text);
                Assert.Contains("Food", history.Text);
                Assert.Contains("Wood", history.Text);
                Assert.Contains("Server-reported cost", history.Text);
                Assert.Contains(1200UL.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), history.Text);
                Assert.Contains(300UL.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), history.Text);

                using var slots = JsonDocument.Parse($$"""
                    {
                      "connected": true,
                      "city_known": true,
                      "known": true,
                      "worker_count": 2,
                      "active_count": 1,
                      "idle_count": 1,
                      "works": [],
                      "worker_slots": [
                        {
                          "worker": 1,
                          "state": "working",
                          "building_id": 100,
                          "building_name": "Headquarters",
                          "building_level": 5,
                          "end_time": {{endTime}}
                        },
                        { "worker": 2, "state": "idle", "building_id": 0 },
                        { "worker": 3, "state": "locked", "building_id": 0 }
                      ]
                    }
                    """);
                window.ApplyQueueState(slots.RootElement);
                Assert.Contains("Slot 1", queueText.Text);
                Assert.Contains("Headquarters", queueText.Text);
                Assert.Contains("Slot 2: idle", queueText.Text);
                Assert.Contains("Slot 3: locked", queueText.Text);

                using var vipUnknown = JsonDocument.Parse("""
                    {
                      "connected": true,
                      "known": true,
                      "worker_count_known": false,
                      "worker_count": null,
                      "active_count": 0,
                      "idle_count": null,
                      "works": [],
                      "worker_slots": [
                        { "worker": 2, "state": "vip_unknown", "building_id": 0 }
                      ]
                    }
                    """);
                window.ApplyQueueState(vipUnknown.RootElement);
                Assert.Contains("total capacity unknown", workers.Text);
                Assert.Contains("VIP unlock status unknown", queueText.Text);
            }
            finally
            {
                Localizer.Instance.SetLanguage(false);
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void RefineryWindow_StartStopFlowAndOptions()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(Program),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            Localizer.Instance.SetLanguage(false);
            var account = new AccountSession("account.json");
            var window = new RefineryWindow(account);
            window.Show();
            try
            {
                var plant = window.FindControl<CheckBox>("PlantCheck");
                var harvest = window.FindControl<CheckBox>("HarvestCheck");
                var level = window.FindControl<CheckBox>("LevelCheck");
                var start = window.FindControl<Button>("StartButton");
                var details = window.FindControl<TextBlock>("DetailsText");
                Assert.NotNull(plant);
                Assert.NotNull(harvest);
                Assert.NotNull(level);
                Assert.NotNull(start);
                Assert.NotNull(details);
                Assert.True(plant!.IsChecked);
                Assert.True(harvest!.IsChecked);
                Assert.True(level!.IsChecked);
                Assert.Equal("Start", start!.Content);

                AccountSession? started = null;
                string? startedMode = null;
                AccountSession? stopped = null;
                window.StartRequested += (startedAccount, mode) =>
                {
                    started = startedAccount;
                    startedMode = mode;
                };
                window.StopRequested += stoppedAccount => stopped = stoppedAccount;

                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(account, started);
                Assert.Equal("plant=1;harvest=1;levelup=1", startedMode);

                window.ApplyState(true, "waiting",
                    "Refining in progress.", 6, 97175, 6, 0, 6, 0, 1796693780);
                Assert.Equal("Stop", start.Content);
                Assert.False(plant.IsEnabled);
                Assert.True(details!.IsVisible);
                Assert.Contains("97,175", details.Text);

                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(account, stopped);

                window.ApplyState(false, "stopped", "Refinery stopped.", 0, 0, 0, 0, 0, 0, 0);
                Assert.Equal("Start", start.Content);
                Assert.True(plant.IsEnabled);
            }
            finally
            {
                Localizer.Instance.SetLanguage(false);
                window.Close();
            }
        }, CancellationToken.None);
    }
}
