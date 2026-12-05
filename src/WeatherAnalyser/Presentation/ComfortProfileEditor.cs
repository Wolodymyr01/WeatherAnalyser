using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal sealed class ComfortProfileEditor : Window
{
    private readonly TextBox name = new();
    private readonly TextBox start = new() { MinWidth = 75 };
    private readonly TextBox end = new() { MinWidth = 75 };
    private readonly TextBox fraction = new() { MinWidth = 70 };
    private readonly CheckBox allDay = new() { Content = UiText.Get("ComfortAllHours"), Margin = new(0, 0, 12, 0) };
    private readonly ComboBox mode = new() { MinWidth = 230, DisplayMemberPath = "Label", SelectedValuePath = "Id" };
    private readonly StackPanel levelPanel = new();
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 6) };
    private readonly List<LevelEditor> levels = [];
    private Guid profileId;

    internal ComfortProfile? Profile { get; private set; }

    internal ComfortProfileEditor(Window owner, ComfortProfile? profile)
    {
        Owner = owner;
        Title = UiText.Get(profile is null ? "ComfortNew" : "ComfortEdit");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(790, SystemParameters.WorkArea.Width);
        Height = Math.Min(710, SystemParameters.WorkArea.Height);
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Ink");
        var root = new DockPanel();
        var bottom = new StackPanel();
        bottom.Children.Add(error);
        bottom.Children.Add(Row(
            Button("ComfortApplyProfile", Apply, isDefault: true),
            new Button { Content = UiText.Get("ComfortClose"), IsCancel = true }));
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var form = new StackPanel();
        form.Children.Add(Field("ComfortName", name));
        form.Children.Add(Row(allDay, Field("ComfortStart", start), Field("ComfortEnd", end)));
        mode.ItemsSource = new[]
        {
            new Choice<ComfortWindowMode>(ComfortWindowMode.AnyHour, UiText.Get("ComfortAnyHour")),
            new Choice<ComfortWindowMode>(ComfortWindowMode.EveryHour, UiText.Get("ComfortEveryHour")),
            new Choice<ComfortWindowMode>(ComfortWindowMode.Fraction, UiText.Get("ComfortFraction"))
        };
        var percent = Field("ComfortPercent", fraction);
        form.Children.Add(Row(Field("ComfortMode", mode), percent));
        mode.SelectionChanged += (_, _) => percent.Visibility = mode.SelectedValue is ComfortWindowMode.Fraction
            ? Visibility.Visible : Visibility.Collapsed;
        void SetHours() => start.IsEnabled = end.IsEnabled = allDay.IsChecked != true;
        allDay.Checked += (_, _) => SetHours();
        allDay.Unchecked += (_, _) => SetHours();
        form.Children.Add(new TextBlock { Text = UiText.Get("ComfortLevels"), FontWeight = FontWeights.SemiBold, Margin = new(0, 10, 0, 6) });
        form.Children.Add(Note("ComfortRuleJoin"));
        form.Children.Add(Note("ComfortBounds"));
        form.Children.Add(levelPanel);
        form.Children.Add(Row(Button("ComfortAddLevel", () =>
        {
            if (levels.Count >= 8) return;
            levels.Add(CreateLevel(new(Guid.NewGuid(), UiText.Format("ComfortLevelDefault", levels.Count + 1), [])));
            ShowLevels();
        }), Button("ComfortExample", LoadExample)));
        root.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var background = new Border { Padding = new(16), Child = root };
        background.SetResourceReference(Border.BackgroundProperty, "Surface");
        Content = background;
        Load(profile ?? new ComfortProfile(Guid.NewGuid(), "", new(default, default, true), ComfortWindowMode.EveryHour, 50,
            [new(Guid.NewGuid(), UiText.Get("ComfortIdeal"), [])]));
        SetHours();
    }

    private void LoadExample()
    {
        var identity = profileId;
        Load(new(identity, UiText.Get("ComfortExampleName"), new(new(12, 0), new(17, 0)), ComfortWindowMode.EveryHour, 50,
        [
            Example("ComfortIdeal", 18, 27), Example("ComfortGood", 14, 35),
            Example("ComfortModerate", 10, null), Example("ComfortTolerable", 5, null)
        ]));
        static ComfortLevel Example(string name, double low, double? high) =>
            new(Guid.NewGuid(), UiText.Get(name), [new([new(ComfortVariable.Temperature, low, high)])]);
    }

    private void Load(ComfortProfile profile)
    {
        profileId = profile.Id;
        name.Text = profile.Name;
        allDay.IsChecked = profile.Window.AllDay;
        start.Text = profile.Window.Start.ToString("HH':'mm", CultureInfo.InvariantCulture);
        end.Text = profile.Window.End.ToString("HH':'mm", CultureInfo.InvariantCulture);
        fraction.Text = profile.RequiredPercent.ToString(CultureInfo.CurrentCulture);
        mode.SelectedValue = profile.Mode;
        levels.Clear();
        levels.AddRange(profile.Levels.Select(CreateLevel));
        ShowLevels();
    }

    private sealed record Choice<T>(T Id, string Label);
    private sealed record RuleEditor(TextBox Group, ComboBox Variable, TextBox Low, TextBox High, FrameworkElement View);
    private sealed record LevelEditor(Guid Id, TextBox Name, List<RuleEditor> Rules, StackPanel Body, StackPanel Entries);

    private LevelEditor CreateLevel(ComfortLevel model)
    {
        var level = new LevelEditor(model.Id, new TextBox { Text = model.Name, MinWidth = 160 }, [], new(), new());
        var heading = Row(Field("ComfortLevelName", level.Name),
            Button("ComfortLevelUp", () => Move(level, -1)), Button("ComfortLevelDown", () => Move(level, 1)),
            Button("ComfortRemove", () =>
            {
                if (levels.Count <= 1) return;
                levels.Remove(level);
                ShowLevels();
            }));
        level.Body.Margin = new(0, 5, 0, 12);
        level.Body.Children.Add(heading);
        level.Body.Children.Add(level.Entries);
        level.Body.Children.Add(Button("ComfortAddRule", () => AddRule(level, 1, new(ComfortVariable.Temperature, null, null))));
        for (var index = 0; index < model.Alternatives.Length; index++)
            foreach (var rule in model.Alternatives[index].Rules) AddRule(level, index + 1, rule);
        if (level.Rules.Count == 0) AddRule(level, 1, new(ComfortVariable.Temperature, null, null));
        return level;
    }

    private void Move(LevelEditor level, int offset)
    {
        var index = levels.IndexOf(level);
        if (index + offset < 0 || index + offset >= levels.Count) return;
        (levels[index], levels[index + offset]) = (levels[index + offset], levels[index]);
        ShowLevels();
        level.Name.Focus();
    }

    private void ShowLevels()
    {
        levelPanel.Children.Clear();
        foreach (var level in levels) levelPanel.Children.Add(level.Body);
    }

    private static void AddRule(LevelEditor level, int groupNumber, ComfortRule rule)
    {
        if (level.Rules.Count >= 96) return;
        var group = Box(groupNumber);
        var low = Box(rule.Minimum);
        var high = Box(rule.Maximum);
        var variable = new ComboBox
        {
            Width = 235, DisplayMemberPath = "Label", SelectedValuePath = "Id",
            ItemsSource = Enum.GetValues<ComfortVariable>().Select(id =>
                new Choice<ComfortVariable>(id, UiText.Format("OptionalValue", UiText.Get("Comfort" + id), Comfort.Unit(id)))).ToArray()
        };
        variable.SelectedValue = rule.Variable;
        RuleEditor? entry = null;
        var view = Row(Field("ComfortGroup", group), Field("ComfortVariable", variable),
            Field("ComfortMinimum", low), Field("ComfortMaximum", high), Button("ComfortRemoveRule", () =>
            {
                if (entry is null || level.Rules.Count <= 1) return;
                level.Rules.Remove(entry);
                level.Entries.Children.Remove(entry.View);
            }));
        entry = new(group, variable, low, high, view);
        level.Rules.Add(entry);
        level.Entries.Children.Add(view);
        static TextBox Box(double? value) => new() { MinWidth = 65, Text = value?.ToString("G", CultureInfo.CurrentCulture) ?? "" };
    }

    private void Apply()
    {
        if (TryRead(out var profile) && profile.IsValid())
        {
            Profile = profile;
            DialogResult = true;
        }
        else error.Text = UiText.Get("ComfortProfileError");
    }

    private bool TryRead(out ComfortProfile profile)
    {
        profile = null!;
        var isAllDay = allDay.IsChecked == true;
        TimeOnly first = default, last = default;
        if (!isAllDay && (!ParseTime(start.Text, out first) || !ParseTime(end.Text, out last))) return false;
        if (mode.SelectedValue is not ComfortWindowMode choice) return false;
        var percent = 50;
        if (choice == ComfortWindowMode.Fraction && !int.TryParse(fraction.Text, out percent)) return false;
        var result = new List<ComfortLevel>();
        foreach (var level in levels)
        {
            var rules = new SortedDictionary<int, List<ComfortRule>>();
            foreach (var input in level.Rules)
            {
                if (!int.TryParse(input.Group.Text, out var group) || group is < 1 or > 8 ||
                    input.Variable.SelectedValue is not ComfortVariable variable ||
                    !Number(input.Low.Text, out var low) || !Number(input.High.Text, out var high)) return false;
                if (!rules.TryGetValue(group, out var clause)) rules[group] = clause = [];
                clause.Add(new(variable, low, high));
            }
            result.Add(new(level.Id, level.Name.Text.Trim(), rules.Values.Select(clause => new ComfortClause(clause.ToArray())).ToArray()));
        }
        profile = new(profileId, name.Text.Trim(), new(first, last, isAllDay), choice, percent, result.ToArray());
        return true;
    }

    private static bool ParseTime(string text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text.Trim(), "HH':'mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private static bool Number(string text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number)) return false;
        value = number;
        return true;
    }

    private static Button Button(string id, Action action, bool isDefault = false)
    {
        var button = new Button
        {
            Content = UiText.Get(id), Margin = new(0, 3, 7, 3), IsDefault = isDefault,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom
        };
        button.Click += (_, _) => action();
        return button;
    }

    private static WrapPanel Row(params UIElement[] children)
    {
        var row = new WrapPanel { Margin = new(0, 3, 0, 3) };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    private static StackPanel Field(string id, Control control)
    {
        var label = new Label { Content = UiText.Get(id), Target = control, Padding = new(0, 0, 0, 3) };
        AutomationProperties.SetName(control, UiText.Get(id));
        return new StackPanel { Margin = new(0, 0, 9, 3), Children = { label, control } };
    }

    private static TextBlock Note(string id) => new()
    {
        Text = UiText.Get(id), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 5)
    };
}
