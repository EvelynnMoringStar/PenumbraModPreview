using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using System.Text.Json;
using PenumbraModPreview.Core.Mods;

namespace PenumbraModPreview.Ipc;

/// <summary>Uses Penumbra's published IPC directly, without taking a compile-time dependency on Penumbra.Api.</summary>
public sealed class PenumbraIpc : IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly IPluginLog log;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICallGateSubscriber<string> getModDirectory;
    private readonly ICallGateSubscriber<Dictionary<string, string>> getModList;
    private readonly ICallGateSubscriber<int, (Guid Id, string Name)?> getCollection;
    private readonly ICallGateSubscriber<Guid, string, string, bool, (int Code, (bool Enabled, int Priority, Dictionary<string, List<string>> Settings, bool Inherited)? Data)> getCurrentModSettings;
    private readonly ICallGateSubscriber<Guid, string, string, bool, bool, int, (int Code, (bool Enabled, int Priority, Dictionary<string, List<string>> Settings, bool Inherited, bool Temporary)? Data)> getCurrentModSettingsWithTemp;
    private string? cachedCollectionPath;
    private DateTime cachedCollectionWriteTime;
    private Dictionary<string, Dictionary<string, int>>? cachedCollection;
    private DateTime nextCheck = DateTime.MinValue;

    public bool IsAvailable { get; private set; }

    public PenumbraIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        pluginInterface = pi;
        getModDirectory = pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        getModList = pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList");
        getCollection = pi.GetIpcSubscriber<int, (Guid Id, string Name)?>("Penumbra.GetCollection");
        getCurrentModSettings = pi.GetIpcSubscriber<Guid, string, string, bool, (int Code, (bool Enabled, int Priority, Dictionary<string, List<string>> Settings, bool Inherited)? Data)>("Penumbra.GetCurrentModSettings.V5");
        getCurrentModSettingsWithTemp = pi.GetIpcSubscriber<Guid, string, string, bool, bool, int, (int Code, (bool Enabled, int Priority, Dictionary<string, List<string>> Settings, bool Inherited, bool Temporary)? Data)>("Penumbra.GetCurrentModSettingsWithTemp");
        CheckAvailability();
    }

    public void Update()
    {
        if (!IsAvailable && DateTime.UtcNow >= nextCheck) CheckAvailability();
    }

    private void CheckAvailability()
    {
        nextCheck = DateTime.UtcNow + RetryInterval;
        var root = TryGetModRoot();
        var nowAvailable = !string.IsNullOrEmpty(root);
        if (nowAvailable == IsAvailable) return;
        IsAvailable = nowAvailable;
        log.Information(nowAvailable ? "Penumbra IPC connected." : "Penumbra IPC unavailable.");
    }

    public string? TryGetModRoot()
    {
        try
        {
            if (!getModDirectory.HasFunction) return null;
            var value = getModDirectory.InvokeFunc();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }

    public Dictionary<string, string>? TryGetModList()
    {
        try
        {
            if (!getModList.HasFunction) return null;
            return getModList.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Debug($"Penumbra GetModList failed: {ex.Message}");
            return null;
        }
    }

    public bool TryGetCurrentModSettings(ModMeta meta, out Dictionary<string, IReadOnlyList<string>> settings)
    {
        settings = new(StringComparer.OrdinalIgnoreCase);
        if (TryGetCurrentModSettingsFromIpc(meta, out settings)) return true;
        return TryReadCurrentSettingsFromFiles(meta, out settings);
    }

    private bool TryGetCurrentModSettingsFromIpc(ModMeta meta, out Dictionary<string, IReadOnlyList<string>> settings)
    {
        settings = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!getCollection.HasFunction) return false;
            Guid collectionId = Guid.Empty;
            foreach (var collectionType in new[] { 226, 0, 224 }) // Current, Yourself, Default
            {
                var collection = getCollection.InvokeFunc(collectionType);
                if (collection is { } value && value.Id != Guid.Empty)
                {
                    collectionId = value.Id;
                    break;
                }
            }
            if (collectionId == Guid.Empty) return false;
            if (getCurrentModSettingsWithTemp.HasFunction)
            {
                var temporary = getCurrentModSettingsWithTemp.InvokeFunc(collectionId, meta.ModDirectory, meta.Name, false, false, 0);
                if (temporary.Code == 0 && temporary.Data is { } tempData)
                {
                    foreach (var pair in tempData.Item3)
                        settings[pair.Key] = pair.Value;
                    return true;
                }
            }
            if (!getCurrentModSettings.HasFunction) return false;
            var result = getCurrentModSettings.InvokeFunc(collectionId, meta.ModDirectory, meta.Name, false);
            if (result.Code != 0 || result.Data is not { } data)
            {
                log.Debug($"Penumbra GetCurrentModSettings({meta.ModDirectory}) code={result.Code}");
                return false;
            }
            foreach (var pair in data.Item3)
                settings[pair.Key] = pair.Value;
            return true;
        }
        catch (Exception ex)
        {
            log.Debug($"Penumbra GetCurrentModSettings failed: {ex.Message}");
            return false;
        }
    }

    private bool TryReadCurrentSettingsFromFiles(ModMeta meta, out Dictionary<string, IReadOnlyList<string>> settings)
    {
        settings = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var configDir = Path.Combine(pluginInterface.ConfigDirectory.Parent?.FullName ?? string.Empty, "Penumbra");
            var activePath = Path.Combine(configDir, "active_collections.json");
            if (!File.Exists(activePath)) return false;
            using var activeDoc = JsonDocument.Parse(File.ReadAllBytes(activePath), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            string? collectionId = null;
            foreach (var key in new[] { "Current", "Yourself", "Default" })
                if (activeDoc.RootElement.TryGetProperty(key, out var idEl) && idEl.ValueKind == JsonValueKind.String)
                {
                    collectionId = idEl.GetString();
                    if (!string.IsNullOrEmpty(collectionId)) break;
                }
            if (string.IsNullOrEmpty(collectionId)) return false;
            var collectionPath = Path.Combine(configDir, "collections", collectionId + ".json");
            if (!File.Exists(collectionPath)) return false;
            var writeTime = File.GetLastWriteTimeUtc(collectionPath);
            if (cachedCollection is null || cachedCollectionPath != collectionPath || cachedCollectionWriteTime != writeTime)
            {
                cachedCollectionPath = collectionPath;
                cachedCollectionWriteTime = writeTime;
                using var collectionDoc = JsonDocument.Parse(File.ReadAllBytes(collectionPath), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                cachedCollection = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
                foreach (var modEntry in collectionDoc.RootElement.EnumerateObject())
                {
                    if (modEntry.Value.ValueKind != JsonValueKind.Object || !modEntry.Value.TryGetProperty("Settings", out var settingsEl) || settingsEl.ValueKind != JsonValueKind.Object) continue;
                    var raw = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var pair in settingsEl.EnumerateObject())
                        if (pair.Value.ValueKind == JsonValueKind.Number && pair.Value.TryGetInt32(out var value)) raw[pair.Name] = value;
                    cachedCollection[modEntry.Name] = raw;
                }
            }
            Dictionary<string, int>? rawSettings = null;
            cachedCollection.TryGetValue(meta.ModDirectory, out rawSettings);
            if (rawSettings is null) cachedCollection.TryGetValue(meta.Name, out rawSettings);
            if (rawSettings is null) return false;

            foreach (var group in meta.Options.GroupBy(o => o.GroupIndex))
            {
                var options = group.ToList();
                if (!rawSettings.TryGetValue(options[0].Group, out var value)) continue;
                var names = new List<string>();
                if (options[0].BitmaskGroup)
                {
                    for (var i = 0; i < options.Count && i < 31; i++)
                        if ((value & (1 << i)) != 0) names.Add(options[i].Option);
                }
                else if (value >= 0 && value < options.Count)
                {
                    names.Add(options[value].Option);
                }
                settings[options[0].Group] = names;
            }
            return settings.Count > 0;
        }
        catch (Exception ex)
        {
            log.Debug($"Penumbra collection file read failed: {ex.Message}");
            return false;
        }
    }

    public void Dispose() { }
}
