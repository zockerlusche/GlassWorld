using GlassWorld.Game.Localization;
using GlassWorld.Game.Ui.Screens;
using GlassWorld.Presentation.Ui;
using Godot;

namespace GlassWorld.Game;

/// <summary>
/// The full UI tour (TL #24631, Marcel: "clicked through to the depth?"): after the normal tour, every card,
/// the conversation, the pointing mode, the help and mailbox actions, the chronicle pages, the pause actions,
/// the settings in English, with large and small UI, high contrast and hidden UI - one picture each. Buttons
/// are pressed by their text key, as a player would click them. Nothing that writes outside the throwaway
/// tour world is pressed (no export, no share, no delete): the tour world has no save place.
/// </summary>
public partial class Main
{
    private const string TourFullArgument = "--ui-tour-full";
    private bool _tourFull;

    /// <summary>Reads <c>--ui-tour-full</c>; true when the argument was it.</summary>
    private bool ReadTourFullArgument(string arg)
    {
        if (!string.Equals(arg, TourFullArgument, StringComparison.Ordinal))
        {
            return false;
        }

        _tourFull = true;
        return true;
    }

    /// <summary>The first button under <paramref name="root"/> whose text key is <paramref name="key"/>, or null.</summary>
    private static BaseButton? ButtonWithKey(Node root, string key)
    {
        foreach (var child in root.GetChildren())
        {
            if (child is Button { Visible: true } button && string.Equals(button.Text, key, StringComparison.Ordinal))
            {
                return button;
            }

            if (child is Control { Visible: false })
            {
                continue;
            }

            if (ButtonWithKey(child, key) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Presses the button with the text key as a click would; false (and a log line) when there is none.</summary>
    private static bool Press(Node root, string key)
    {
        if (ButtonWithKey(root, key) is not { Disabled: false } button)
        {
            GD.Print($"UI_TOUR_FULL no button {key}");
            return false;
        }

        // A click on a toggle flips it (toggled) and then presses it: handlers that listen to Pressed run too.
        if (button.ToggleMode)
        {
            button.ButtonPressed = !button.ButtonPressed;
        }

        button.EmitSignal(BaseButton.SignalName.Pressed);
        return true;
    }

    private async Task FullTourAsync(string first, Func<string, Task> take)
    {
        var screen = _screen!;
        var ids = _world!.Host!.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).Select(i => i.Id).ToList();

        // 29. The corners of Variante A (A1682), the standard: portraits (their still pictures render one by one),
        // every round button's window, help and gifts from the menu.
        screen.ShowZonesForShots(true);
        for (var i = 0; i < 120 && screen.PortraitsForShots.PicturesShown < screen.PortraitsForShots.Count; i++)
        {
            await Frames(1);
        }

        GD.Print($"UI_TOUR_FULL portraits {screen.PortraitsForShots.PicturesShown}/{screen.PortraitsForShots.Count}");
        await take("29_ecken");
        foreach (var key in GameScreen.PanelKeysForShots(true))
        {
            screen.OpenPanelForShots(key);
            await take($"29_ecken_{key}");
        }

        screen.OpenPanelForShots(null);
        OpenPause();
        if (_pause is not null && Press(_pause, "ui.pause.help"))
        {
            await take("29_ecken_menue_hilfe");
        }

        screen.OpenPanelForShots(null);
        if (screen.PortraitsForShots.RowButtons.Count > 0)
        {
            screen.PortraitsForShots.RowButtons[^1].EmitSignal(BaseButton.SignalName.Pressed);
            await take("29_ecken_portraet_klick");
        }

        screen.ShowCardForShots(null, expand: false);

        // A1684 (B2607): the log in its corner - a few lines; opened with categories and a search.
        var (closedShown, held) = screen.LogForShots(open: false, category: null, search: string.Empty);
        GD.Print($"UI_TOUR_FULL log closed shows {closedShown} of {held}");
        var (openShown, _) = screen.LogForShots(open: true, category: null, search: string.Empty);
        GD.Print($"UI_TOUR_FULL log open shows {openShown}");
        await take("29_verlauf_offen");
        var (thoughts, _) = screen.LogForShots(open: true, category: "thought", search: string.Empty);
        GD.Print($"UI_TOUR_FULL log thoughts {thoughts}");
        await take("29_verlauf_gedanken");
        var (important, _) = screen.LogForShots(open: true, category: "important", search: string.Empty);
        GD.Print($"UI_TOUR_FULL log important {important}");
        await take("29_verlauf_wichtiges");
        var (found, _) = screen.LogForShots(open: true, category: null, search: "Wasser");
        GD.Print($"UI_TOUR_FULL log search 'Wasser' {found}");
        await take("29_verlauf_suche");
        screen.LogForShots(open: false, category: null, search: string.Empty);

        // B2749 (TL #25515): with many inhabitants (--inhabitants=50) the corner shows only the important ones and
        // '+N'; '+N' opens the window with all of them, which searches, filters and pins.
        var portraits = screen.PortraitsForShots;
        GD.Print($"UI_TOUR_FULL corner shows {portraits.Count} of {ids.Count}, +{portraits.More}");
        // A1791 (Marcel W2242): a thing's info - name, maker, what the inhabitants know, the ground.
        GD.Print($"UI_TOUR_FULL thing info {screen.OpenSomeThingForShots() ?? "-"}");
        await take("29_ding_info");
        screen.CloseThingForShots();

        // A1752 (B2792): each portrait state once - knock (ring pulses), worry, aha (star), question, none.
        screen.PortraitStatesForShots(true);
        await take("29_ecken_zustaende");
        GD.Print($"UI_TOUR_FULL portrait states {string.Join(',', portraits.RowButtons.OfType<GlassWorld.Game.Ui.Components.GwPortraitRow>().Select(r => r.Portrait.State))}");
        screen.PortraitStatesForShots(false);
        if (portraits.More > 0)
        {
            await take("29_ecken_viele");
            portraits.MoreButton.EmitSignal(BaseButton.SignalName.Pressed);
            await take("29_ecken_plus_alle_bewohner");
            GD.Print($"UI_TOUR_FULL inhabitants window {screen.InhabitantRowsForShots} rows");
            var name = _world!.Host!.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).Select(i => i.Name).OfType<string>().FirstOrDefault() ?? "1";
            screen.FindInhabitantsForShots(name[..Math.Min(3, name.Length)], InhabitantFilter.All);
            GD.Print($"UI_TOUR_FULL inhabitants search '{name[..Math.Min(3, name.Length)]}' {screen.InhabitantRowsForShots} rows");
            await take("29_ecken_bewohner_suche");
            screen.FindInhabitantsForShots(string.Empty, InhabitantFilter.Asking);
            GD.Print($"UI_TOUR_FULL inhabitants filter asking {screen.InhabitantRowsForShots} rows");
            await take("29_ecken_bewohner_filter");
            screen.FindInhabitantsForShots(string.Empty, InhabitantFilter.All);
            screen.OpenPanelForShots(null);
        }

        // 30. Every inhabitant's card, the last one unfolded; the conversation and the pointing mode.
        // Four cards are enough to see them (a tour with 50 inhabitants would take 50 pictures).
        for (var i = 0; i < Math.Min(ids.Count, 4); i++)
        {
            screen.ShowCardForShots(ids[i], expand: false);
            await take($"30_karte_{i + 1}_{ids[i]}");
        }

        screen.ShowCardForShots(ids[^1], expand: true);
        await take("30_karte_letzte_aufgeklappt");

        // D957 v4 (table 1): a button's window takes the card's place; its '×' leads back to the card.
        screen.OpenPanelForShots("mailbox");
        await take("30_postfach_statt_karte");
        GD.Print($"UI_TOUR_FULL close leads to {screen.PressCloseForShots() ?? "nothing"}");
        await take("30_kreuz_zurueck_zur_karte");

        // S2 (A1683): 'whisper' at the question on top turns the one talk field to it.
        foreach (var id in ids)
        {
            screen.ShowCardForShots(id, expand: false);
            if (ButtonWithKey(screen, "ui.question.answer") is { Disabled: false } && Press(screen, "ui.question.answer"))
            {
                await take("30_karte_zufluestern");
                break;
            }
        }

        screen.ShowCardForShots(first, expand: false);
        screen.ShowTalkForShots("Hallo, was machst du gerade?");
        await take("31_gespraech_gesendet");
        if (Press(screen, "ui.card.point"))
        {
            await take("31_zeigen_modus");
            Press(screen, "ui.card.point");
        }

        // The sentence goes out; the conversation's last lines stand above the field (B2603: one conversation).
        screen.SubmitTalkForShots();
        for (var i = 0; i < 240 && !screen.CardShowsTalkForShots; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        await take("31_gespraech_verlauf");

        screen.ShowCardForShots(null, expand: false);

        // 32. Side windows a step deeper: earlier chronicle day, mailbox history, help actions.
        screen.OpenPanelForShots("chronicle");
        if (Press(screen, "ui.chronicle.earlier"))
        {
            await take("32_chronik_frueher");
        }

        if (Press(screen, "ui.chronicle.later"))
        {
            await take("32_chronik_spaeter");
        }

        // The mailbox shows its history below the open messages (a heading, nothing to press).
        screen.OpenPanelForShots("mailbox");
        await take("32_postfach_verlauf");

        // A gift button's text is filled in (thing and cost): it is found by its name. Pressing it only starts
        // placing; nothing is placed without a click into the world.
        screen.OpenPanelForShots("help");
        if (screen.FindChildren($"*{GameScreen.HelpGiveName}*", nameof(Button), true, false).OfType<Button>().FirstOrDefault(b => b.IsVisibleInTree() && !b.Disabled) is { } give)
        {
            give.EmitSignal(BaseButton.SignalName.Pressed);
            await take("32_hilfe_gabe");
        }
        else
        {
            GD.Print($"UI_TOUR_FULL no button {GameScreen.HelpGiveName}");
        }

        screen.OpenPanelForShots(null);

        // 33. The pause menu's own steps: "save" in a world without a save place, then back.
        OpenPause();
        if (_pause is not null && Press(_pause, "ui.pause.save"))
        {
            await take("33_pause_speichern");
        }

        _pause?.Close();
        await Frames(2);

        // 34. Display variants: hidden UI, high contrast, large and small UI and text.
        var normal = _settings;
        foreach (var (tag, variant) in new (string, PlayerSettings)[]
        {
            ("ui_ausgeblendet", normal with { HideUi = true }),
            ("hoher_kontrast", normal with { HighContrast = true }),
            ("ui_gross_150", normal with { UiScale = 1.5, TextScale = 1.5 }),
            ("ui_gross_200", normal with { UiScale = 2.0, TextScale = 2.0 }), // A3135: the largest size (B2513, ui tokens max)
            ("ui_klein_075", normal with { UiScale = 0.75, TextScale = 0.75 }),
        })
        {
            ApplySettings(variant);
            await take($"34_{tag}_spiel");
            if (!variant.HideUi)
            {
                screen.ShowCardForShots(first, expand: true);
                await take($"34_{tag}_karte");
                screen.ShowCardForShots(null, expand: false);
            }
        }

        ApplySettings(normal);

        // 35. English: the game, the card, every side window and every settings tab (B2470).
        ApplySettings(normal with { Language = "en" });
        TextCatalogs.SetLanguage("en");
        await take("35_en_spiel");
        screen.ShowCardForShots(first, expand: true);
        await take("35_en_karte");
        screen.ShowCardForShots(null, expand: false);
        foreach (var key in GameScreen.PanelKeysForShots(true))
        {
            screen.OpenPanelForShots(key);
            await take($"35_en_{key}");
        }

        screen.OpenPanelForShots(null);
        SettingsWindow? settings = null;
        OpenSettings(window =>
        {
            settings = window as SettingsWindow;
            screen.ShowWindow(window, modal: true);
        });
        if (settings is not null)
        {
            foreach (var tab in settings.TabKeys)
            {
                settings.ShowTab(tab);
                await take($"35_en_einstellungen_{tab.Replace("ui.settings.tab.", string.Empty, StringComparison.Ordinal)}");
            }

            settings.Close();
        }

        ApplySettings(normal with { Language = "de" });
        TextCatalogs.SetLanguage("de");
        await Frames(2);
    }
}
