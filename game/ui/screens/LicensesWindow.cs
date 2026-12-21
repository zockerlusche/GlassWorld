using GlassWorld.Game.Ui.Components;
using GlassWorld.Presentation.Ui;
using Godot;

namespace GlassWorld.Game.Ui.Screens;

/// <summary>
/// The licence window (A1426, B10 R5/S6): on the left every component that ships with the game - name, version,
/// licence, part - and on the right the licence text of the chosen one, unchanged and in its own language (the
/// texts are legal texts: never translated), with where it comes from. The frame and its words are DE/EN keys.
/// Opened from the main menu and from Settings > Game. A missing folder or file says so calmly.
/// </summary>
public static class LicensesWindow
{
    /// <summary>The title key (also the key the window's place is remembered by).</summary>
    public const string TitleKey = "ui.licenses.title";

    /// <summary>Builds the window over the licence folder (<see cref="LicenseIndex.Folder"/>; null = not found).</summary>
    /// <param name="folder">The licence folder, or null.</param>
    /// <param name="style">The UI style.</param>
    public static GwWindow Build(string? folder, UiStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        var window = new GwWindow { Name = "Licenses" };
        window.Setup(TitleKey, style);
        var entries = LicenseIndex.Load(folder);
        window.AddAction("ui.common.close").Pressed += window.Close;

        var intro = new Label { Text = "ui.licenses.intro", AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        window.Content.AddChild(intro);
        if (folder is null || entries.Count == 0)
        {
            window.Content.AddChild(new Label { Text = "ui.licenses.missing", AutowrapMode = TextServer.AutowrapMode.WordSmart });
            return window;
        }

        var tokens = style.Tokens.Window;
        var body = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", tokens.Gap);
        var table = new GwTable
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(tokens.SidePanelWidth, tokens.TableMinHeight * 2),
        };
        table.Setup(
            [new GwColumn("ui.licenses.column.name", false), new GwColumn("ui.licenses.column.license", false), new GwColumn("ui.licenses.column.part", false)],
            "ui.licenses.missing");
        table.SetRows([.. entries.Select((e, i) => new GwRow(
            e.Id,
            [e.Name, e.License, TranslationServer.Translate(LicenseIndex.PartKey(e.Part))],
            [i, i, LicenseIndex.Parts.ToList().IndexOf(e.Part)]))]);
        body.AddChild(table);

        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        var heading = new Label { AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        var source = new Label { AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        var text = new RichTextLabel
        {
            Name = "LicenseText",
            AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled,
            BbcodeEnabled = false,
            ScrollActive = true,
            SelectionEnabled = true,
            ContextMenuEnabled = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(tokens.SidePanelWidth * 1.4f, tokens.TableMinHeight * 2),
        };
        right.AddChild(heading);
        right.AddChild(source);
        right.AddChild(text);
        body.AddChild(right);
        window.Content.AddChild(body);
        window.Content.AddChild(new Label { Text = "ui.licenses.models_hint", AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        void Show(string id)
        {
            var entry = entries.FirstOrDefault(e => e.Id == id);
            if (entry is null)
            {
                return;
            }

            heading.Text = $"{entry.Name} {entry.Version} - {entry.License}";
            source.Text = TextFill.Fill(TranslationServer.Translate("ui.licenses.source"), new Dictionary<string, string>
            {
                ["source"] = string.Join(" · ", entry.Files.Select(f => f.Source)),
            });

            // Every file of the entry one after the other, each unchanged; a missing one is said in words.
            var parts = entry.Files.Select(f => LicenseIndex.ReadText(folder, f) is { } read
                ? read
                : TextFill.Fill(TranslationServer.Translate("ui.licenses.file_missing"), new Dictionary<string, string> { ["file"] = f.Path }));
            text.Text = string.Join("\n\n----------------------------------------\n\n", parts);
            text.ScrollToLine(0);
        }

        table.RowSelected += Show;
        Show(entries[0].Id);
        return window;
    }
}
