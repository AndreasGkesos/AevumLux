using System.Collections.ObjectModel;
using System.Text.Json;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Implementations;
using AevumLux.Core.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AevumLux.ViewModels;

/// <summary>ViewModel for the Session History page: a read-only view of this session's activity.</summary>
public sealed partial class SessionHistoryViewModel : ObservableObject
{
    private readonly ISessionHistoryService _sessionHistory;

    public ObservableCollection<HistoryItem> Items { get; } = [];

    /// <summary>0 is "All"; every other index is a <see cref="SessionEntryType"/> plus one.</summary>
    [ObservableProperty]
    private int _filterIndex;

    [ObservableProperty]
    private bool _isEmpty;

    public SessionHistoryViewModel(ISessionHistoryService sessionHistory)
    {
        _sessionHistory = sessionHistory;
        Refresh();
    }

    partial void OnFilterIndexChanged(int value) => Refresh();

    [RelayCommand]
    private void Clear()
    {
        _sessionHistory.Clear();
        Refresh();
    }

    private void Refresh()
    {
        Items.Clear();

        foreach (var entry in _sessionHistory.Entries)
        {
            if (FilterIndex > 0 && (int)entry.EntryType != FilterIndex - 1)
                continue;

            Items.Add(new HistoryItem(entry));
        }

        IsEmpty = Items.Count == 0;
    }
}

/// <summary>Display model for one history entry.</summary>
public sealed class HistoryItem(SessionEntry entry)
{
    public string Title { get; } = entry.Title;

    public string Subtitle { get; } = $"{TypeName(entry.EntryType)} · {entry.CreatedAt.ToLocalTime():HH:mm:ss}";

    public string Glyph { get; } = entry.EntryType switch
    {
        SessionEntryType.JwtDecoded => "\uE8D7",
        SessionEntryType.DiscoveryFetched => "\uE773",
        SessionEntryType.TokenValidated => "\uE73E",
        SessionEntryType.FlowSimulated => "\uE768",
        _ => "\uE946",
    };

    public string Payload { get; } = Pretty(entry.PayloadJson);

    private static string TypeName(SessionEntryType type) => type switch
    {
        SessionEntryType.JwtDecoded => "JWT decoded",
        SessionEntryType.DiscoveryFetched => "Discovery fetched",
        SessionEntryType.TokenValidated => "Token validated",
        SessionEntryType.FlowSimulated => "Flow run",
        SessionEntryType.TokenAction => "Token action",
        _ => "Claims inspected",
    };

    private static string Pretty(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, HistoryPayload.DisplayOptions);
        }
        catch (JsonException)
        {
            return json;
        }
    }
}
