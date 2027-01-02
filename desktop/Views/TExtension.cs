using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;
using VoxPilot.Services;

namespace VoxPilot.Views;

/// <summary>Used in XAML as {v:T ...} with the English text: shows the translation and follows language changes live.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")]
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider services) =>
        new Binding(nameof(Entry.Value)) { Source = Entry.For(Key), Mode = BindingMode.OneWay }.ProvideValue(services);

    private sealed class Entry : INotifyPropertyChanged
    {
        private static readonly Dictionary<string, Entry> All = [];
        private readonly string _key;

        private Entry(string key) => _key = key;

        public static Entry For(string key)
        {
            lock (All)
            {
                if (All.Count == 0) UiText.LanguageChanged += RefreshAll;
                if (!All.TryGetValue(key, out var entry)) All[key] = entry = new Entry(key);
                return entry;
            }
        }

        public string Value => UiText.T(_key);
        public event PropertyChangedEventHandler? PropertyChanged;

        private static void RefreshAll()
        {
            lock (All)
                foreach (var e in All.Values) e.PropertyChanged?.Invoke(e, new PropertyChangedEventArgs(nameof(Value)));
        }
    }
}
