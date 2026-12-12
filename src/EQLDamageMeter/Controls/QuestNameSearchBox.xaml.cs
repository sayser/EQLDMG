using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Controls;

public partial class QuestNameSearchBox : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(QuestNameSearchBox),
        new FrameworkPropertyMetadata(string.Empty,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnTextChanged));

    public static readonly RoutedEvent SuggestionChosenEvent = EventManager.RegisterRoutedEvent(
        nameof(SuggestionChosen), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(QuestNameSearchBox));

    private bool _updatingFromControl;
    private bool _updatingFromSource;
    private bool _applyingSuggestion;
    private QuestTrackerViewModel? _questTracker;

    public QuestNameSearchBox()
    {
        InitializeComponent();
        Loaded += (_, _) => AttachTracker(ResolveTracker());
        Unloaded += (_, _) =>
        {
            AttachTracker(null);
            CloseSuggestions();
        };
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded) AttachTracker(ResolveTracker());
        };
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public event RoutedEventHandler SuggestionChosen
    {
        add => AddHandler(SuggestionChosenEvent, value);
        remove => RemoveHandler(SuggestionChosenEvent, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (QuestNameSearchBox)d;
        if (control._updatingFromControl) return;
        control._updatingFromSource = true;
        try
        {
            var text = e.NewValue as string ?? string.Empty;
            if (control.InputBox.Text != text)
                control.InputBox.Text = text;
        }
        finally
        {
            control._updatingFromSource = false;
        }
        if (control.InputBox.IsKeyboardFocused)
            control.RefreshSuggestions();
        else
            control.CloseSuggestions();
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingFromSource || _applyingSuggestion) return;
        _updatingFromControl = true;
        try
        {
            SetCurrentValue(TextProperty, InputBox.Text ?? string.Empty);
        }
        finally
        {
            _updatingFromControl = false;
        }

        RefreshSuggestions();
    }

    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSuggestions();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && SuggestionPopup.IsOpen && SuggestionList.Items.Count > 0)
        {
            if (SuggestionList.SelectedIndex < 0) SuggestionList.SelectedIndex = 0;
            else SuggestionList.SelectedIndex =
                Math.Min(SuggestionList.SelectedIndex + 1, SuggestionList.Items.Count - 1);
            SuggestionList.ScrollIntoView(SuggestionList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up && SuggestionPopup.IsOpen && SuggestionList.Items.Count > 0)
        {
            if (SuggestionList.SelectedIndex < 0) SuggestionList.SelectedIndex = 0;
            else SuggestionList.SelectedIndex = Math.Max(SuggestionList.SelectedIndex - 1, 0);
            SuggestionList.ScrollIntoView(SuggestionList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Enter or Key.Tab && SuggestionPopup.IsOpen &&
            SuggestionList.SelectedItem is string selected)
        {
            ApplySuggestion(selected);
            e.Handled = e.Key == Key.Enter;
        }

        if (e.Key == Key.Enter && !e.Handled)
        {
            CloseSuggestions();
            RaiseEvent(new RoutedEventArgs(SuggestionChosenEvent));
            e.Handled = true;
        }
    }

    private void InputBox_LostFocus(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_applyingSuggestion) return;
            if (SuggestionPopup.IsOpen && SuggestionBorder.IsMouseOver) return;
            if (!IsKeyboardFocusWithin) CloseSuggestions();
        });
    }

    private void SuggestionBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        e.Handled = true;

    private void SuggestionList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = FindListBoxItem(e.OriginalSource as DependencyObject);
        if (item?.DataContext is string selected)
        {
            ApplySuggestion(selected);
            e.Handled = true;
        }
    }

    private void SuggestionList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SuggestionList.SelectedItem is string selected)
        {
            ApplySuggestion(selected);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseSuggestions();
            InputBox.Focus();
            e.Handled = true;
        }
    }

    private void ApplySuggestion(string selected)
    {
        _applyingSuggestion = true;
        try
        {
            _updatingFromControl = true;
            try
            {
                SetCurrentValue(TextProperty, selected);
                InputBox.Text = selected;
                InputBox.CaretIndex = selected.Length;
            }
            finally
            {
                _updatingFromControl = false;
            }

            CloseSuggestions();
            InputBox.Focus();
            RaiseEvent(new RoutedEventArgs(SuggestionChosenEvent));
        }
        finally
        {
            _applyingSuggestion = false;
        }
    }

    private void CloseSuggestions()
    {
        SuggestionPopup.IsOpen = false;
        SuggestionList.SelectedIndex = -1;
    }

    private void RefreshSuggestions()
    {
        var query = InputBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(query))
        {
            CloseSuggestions();
            return;
        }

        var matches = ResolveSuggestions(query);
        if (matches.Count == 0)
        {
            CloseSuggestions();
            return;
        }

        SuggestionList.ItemsSource = matches;
        SuggestionList.SelectedIndex = -1;
        SuggestionPopup.IsOpen = true;
    }

    private IReadOnlyList<string> ResolveSuggestions(string query)
        => ResolveTracker()?.FindMatches(query) ?? [];

    private QuestTrackerViewModel? ResolveTracker()
    {
        if (DataContext is QuestTrackerViewModel quest)
            return quest;

        return (Window.GetWindow(this)?.DataContext as MainViewModel)?.QuestTracker;
    }

    private void AttachTracker(QuestTrackerViewModel? questTracker)
    {
        if (ReferenceEquals(_questTracker, questTracker)) return;
        if (_questTracker is not null)
        {
            _questTracker.AmbiguousSearchSubmitted -= OnAmbiguousSearchSubmitted;
            PropertyChangedEventManager.RemoveHandler(_questTracker, OnCatalogChanged,
                nameof(QuestTrackerViewModel.CatalogSummary));
        }
        _questTracker = questTracker;
        if (_questTracker is not null)
        {
            _questTracker.AmbiguousSearchSubmitted += OnAmbiguousSearchSubmitted;
            PropertyChangedEventManager.AddHandler(_questTracker, OnCatalogChanged,
                nameof(QuestTrackerViewModel.CatalogSummary));
        }
    }

    private void OnAmbiguousSearchSubmitted(object? sender, EventArgs e)
    {
        // Applies to keyboard submit and the separate Open button.
        InputBox.Focus();
        RefreshSuggestions();
    }

    private void OnCatalogChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (InputBox.IsKeyboardFocused) RefreshSuggestions();
    }

    private static ListBoxItem? FindListBoxItem(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is ListBoxItem item) return item;
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }
}
