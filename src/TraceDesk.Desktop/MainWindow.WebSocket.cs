using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private readonly TabItem socketTab = new() { Header = "WebSocket", Visibility = Visibility.Collapsed };
    private readonly ObservableCollection<SocketMessage> socketRows = [];
    private readonly JsonTextView socketBody = new(folding: true);
    private readonly TextBlock socketCount = new() { Margin = new Thickness(5, 2, 5, 2) };
    private readonly DataGrid socketTable = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
        CanUserSortColumns = false, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column };
    private long socketTotal = -1;
    private SocketHistory? currentSocket;

    private void SetupSocketTab()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = new(2, GridUnitType.Star) });
        grid.RowDefinitions.Add(new() { Height = new(4) });
        grid.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        var detail = new TextBlock { Margin = new Thickness(5, 2, 5, 2), VerticalAlignment = VerticalAlignment.Center };
        var bar = new DockPanel();
        Ui.Dock(bar, socketCount, Dock.Left);
        bar.Children.Add(detail);
        grid.Children.Add(bar);
        socketTable.Columns.Add(new DataGridTemplateColumn { Header = "Время", Width = 108, CellTemplate = (DataTemplate)FindResource("SocketClock"),
            ClipboardContentBinding = new Binding(nameof(SocketMessage.Clock)) });
        socketTable.Columns.Add(new DataGridTemplateColumn { CellTemplate = (DataTemplate)FindResource("SocketDirectionCell"), Width = 30 });
        socketTable.Columns.Add(new DataGridTextColumn { Header = "Данные", Binding = new Binding(nameof(SocketMessage.Sample)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        socketTable.ItemsSource = socketRows;
        socketTable.SelectionChanged += (_, _) =>
        {
            var message = socketTable.SelectedItem as SocketMessage;
            string content = message == null ? "" : message.Kind == "text" ? Ui.PrettyBody(message.Content) : message.Content;
            detail.Text = message is { Preview.Length: > 0 } ? message.Detail : "";
            socketBody.Text = content;
        };
        grid.Children.Add(socketTable);
        Grid.SetRow(socketTable, 1);
        var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        grid.Children.Add(splitter);
        Grid.SetRow(splitter, 2);
        grid.Children.Add(socketBody);
        Grid.SetRow(socketBody, 3);
        socketTab.Content = grid;
        ResponseTabs.Items.Add(socketTab);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => RefreshSocket();
        grid.IsVisibleChanged += (_, _) =>
        {
            if (grid.IsVisible) { RefreshSocket(); timer.Start(); } else timer.Stop();
        };
        Closed += (_, _) => timer.Stop();
    }

    private void SelectSocket(SocketHistory? history)
    {
        if (ReferenceEquals(history, currentSocket)) return;
        currentSocket = history;
        socketTotal = -1;
        socketRows.Clear();
        socketBody.Clear();
        socketTab.Visibility = history == null ? Visibility.Collapsed : Visibility.Visible;
        if (history != null) { ResponseTabs.SelectedItem = socketTab; RefreshSocket(); }
        else if (socketTab.IsSelected) ResponseTabs.SelectedIndex = 1;
    }

    private void RefreshSocket()
    {
        if (currentSocket?.ReadSince(socketTotal) is not { } snapshot) return;
        long dropped = snapshot.Total - snapshot.Messages.Length;
        int retained = (int)Math.Max(0, socketTotal - dropped);
        if (retained == 0) socketRows.Clear();
        else while (socketRows.Count > retained) socketRows.RemoveAt(0);
        for (int i = retained; i < snapshot.Messages.Length; i++) socketRows.Add(snapshot.Messages[i]);
        socketTotal = snapshot.Total;
        socketCount.Text = $"Событий: {socketTotal}" + (dropped > 0 ? $" · Ранних событий за пределами журнала: {dropped}" : "");
        if (socketTable.SelectedIndex < 0 && socketRows.Count > 0) socketTable.SelectedIndex = 0;
    }
}
