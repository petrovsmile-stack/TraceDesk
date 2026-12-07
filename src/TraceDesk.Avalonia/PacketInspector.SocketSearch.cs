using System.Buffers;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector
{
    private readonly DispatcherTimer socketSearchDebounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly HashSet<SocketMessage> pendingSocketMatches = new(ReferenceEqualityComparer.Instance);
    private CancellationTokenSource? socketSearchWork;
    private HashSet<SocketMessage>? socketMatches;
    private string? appliedSocketQuery;

    private void SetupSocketSearch()
    {
        SocketDirectionFilter.SelectionChanged += (_, _) => ApplySocketFilters();
        SocketSearch.TextChanged += (_, _) => RestartSocketSearch();
        CloseSocketSearchButton.Click += (_, _) => CloseSocketSearch(focusTable: true);
        socketSearchDebounce.Tick += (_, _) =>
        {
            socketSearchDebounce.Stop();
            StartSocketSearch();
        };
    }

    private void OpenSocketSearch()
    {
        SocketSearchPanel.IsVisible = true;
        SocketSearch.Focus();
        SocketSearch.SelectAll();
    }

    private void CloseSocketSearch(bool focusTable = false)
    {
        if (!SocketSearchPanel.IsVisible) return;
        SocketSearchPanel.IsVisible = false;
        SocketSearch.Clear();
        RestartSocketSearch();
        if (focusTable) SocketTable.Focus();
    }

    private void CancelSocketSearch()
    {
        socketSearchDebounce.Stop();
        socketSearchWork?.Cancel();
        socketSearchWork = null;
        pendingSocketMatches.Clear();
        appliedSocketQuery = null;
    }

    private void RestartSocketSearch()
    {
        CancelSocketSearch();
        if (string.IsNullOrEmpty(SocketSearch.Text))
        {
            socketMatches = null;
            ApplySocketFilters();
        }
        else
        {
            socketSearchDebounce.Start();
            UpdateSocketRows();
        }
    }

    private async void StartSocketSearch()
    {
        if (socketSearchWork != null || socketSearchDebounce.IsEnabled || SocketSearch.Text is not { Length: > 0 } query) return;
        bool rebuild = query != appliedSocketQuery;
        if (!rebuild && pendingSocketMatches.Count == 0) return;

        using var operation = new CancellationTokenSource();
        socketSearchWork = operation;
        long observedTotal = socketTotal;
        var candidates = rebuild ? socketRows.ToArray() : pendingSocketMatches.ToArray();
        pendingSocketMatches.Clear();
        try
        {
            var matches = await Task.Run(() => FindSocketMatches(candidates, query, operation.Token), operation.Token);
            if (operation.IsCancellationRequested || query != SocketSearch.Text) return;

            // A live update can evict candidates while the background search is running.
            if (observedTotal != socketTotal)
                matches.IntersectWith(new HashSet<SocketMessage>(socketRows, ReferenceEqualityComparer.Instance));
            if (rebuild) socketMatches = matches;
            else socketMatches!.UnionWith(matches);
            appliedSocketQuery = query;
            ApplySocketFilters();
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(socketSearchWork, operation))
            {
                socketSearchWork = null;
                if (pendingSocketMatches.Count != 0) StartSocketSearch();
            }
        }
    }

    private void ApplySocketFilters()
    {
        string? direction = (SocketDirectionFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        var matches = socketMatches;
        var selected = SocketTable.SelectedItem as SocketMessage;
        socketView.Filter = direction is null && matches is null ? null : item =>
        {
            var message = (SocketMessage)item;
            return (direction is null || message.Direction == direction) && (matches is null || matches.Contains(message));
        };
        if (selected is not null && socketView.Contains(selected)) SocketTable.SelectedItem = selected;
        UpdateSocketRows();
    }

    private static HashSet<SocketMessage> FindSocketMatches(SocketMessage[] candidates, string query, CancellationToken token)
    {
        var matches = new HashSet<SocketMessage>(ReferenceEqualityComparer.Instance);
        var hex = HexSocketSearch.Parse(query);
        foreach (var message in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (message.Preview.Length == 0) continue;
            bool found = message.Kind == "text" ? ContainsSocketText(message.Preview, query)
                : hex != null && hex.Contains(message.Preview);
            if (found) matches.Add(message);
        }
        return matches;
    }

    private static bool ContainsSocketText(byte[] preview, string query)
    {
        var buffer = ArrayPool<char>.Shared.Rent(preview.Length);
        try
        {
            int length = Encoding.UTF8.GetChars(preview, buffer);
            ReadOnlySpan<char> text = buffer.AsSpan(0, length);
            return text.Contains(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }
        finally { ArrayPool<char>.Shared.Return(buffer); }
    }

    private sealed class HexSocketSearch
    {
        private readonly byte[] pattern;
        private readonly int[] prefix;

        private HexSocketSearch(byte[] pattern)
        {
            this.pattern = pattern;
            prefix = new int[pattern.Length];
            for (int i = 1; i < pattern.Length; i++) prefix[i] = Advance(pattern[i], prefix[i - 1]);
        }

        internal static HexSocketSearch? Parse(string query)
        {
            var pattern = new byte[query.Length];
            for (int i = 0; i < query.Length; i++)
            {
                int digit = query[i] switch
                {
                    >= '0' and <= '9' => query[i] - '0',
                    >= 'A' and <= 'F' => query[i] - 'A' + 10,
                    >= 'a' and <= 'f' => query[i] - 'a' + 10,
                    _ => -1
                };
                if (digit < 0) return null;
                pattern[i] = (byte)digit;
            }
            return new HexSocketSearch(pattern);
        }

        internal bool Contains(ReadOnlySpan<byte> bytes)
        {
            if (pattern.Length > bytes.Length * 2L) return false;
            int matched = 0;
            // Match on both nibbles so odd-length queries and matches between bytes still work.
            foreach (byte value in bytes)
            {
                matched = Advance(value >> 4, matched);
                if (matched == pattern.Length) return true;
                matched = Advance(value & 15, matched);
                if (matched == pattern.Length) return true;
            }
            return false;
        }

        private int Advance(int digit, int matched)
        {
            while (matched > 0 && pattern[matched] != digit) matched = prefix[matched - 1];
            return pattern[matched] == digit ? matched + 1 : matched;
        }
    }
}
