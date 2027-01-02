using System.Windows.Controls;
using VoxPilot.Services;

namespace VoxPilot.Views.Pages;

public partial class CommandsPage : UserControl, ISettingsPage
{
    public sealed record Item(string Say, string Does);
    public sealed record Group(string Name, List<Item> Items);

    private readonly bool _slovenian;

    public CommandsPage(AssistantHost host)
    {
        _slovenian = UiText.Language == "sl";
        InitializeComponent();
        Fill("");
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => Fill(Search.Text.Trim());

    private void Fill(string query)
    {
        bool Matches(CommandExample c) => query.Length == 0
            || c.English.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || c.Slovenian.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || UiText.T(c.Does).Contains(query, StringComparison.CurrentCultureIgnoreCase);

        Groups.ItemsSource = CommandCatalog.All.Where(Matches).GroupBy(c => c.Group)
            .Select(g => new Group(UiText.T(g.Key), g.Select(c => new Item(
                _slovenian ? $"»{c.Slovenian}«  ·  “{c.English}”" : UiText.Quote(c.English), UiText.T(c.Does))).ToList()))
            .ToList();
    }
}
