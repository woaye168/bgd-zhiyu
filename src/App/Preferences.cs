using System.Text.Json;

namespace Zhiyu;

internal sealed partial class Dashboard
{
    private sealed record Preferences(bool CloseToTray = false, bool RestoreSites = false)
    {
        public string[] Running { get; init; } = [];
    }

    private Preferences preferences = new();
    private bool runningPending;
    private string PreferencesPath => Path.Combine(store.Root, "preferences.json");
    private bool isolatedProfile;
    private string login = "off";

    private void LoadPreferences(bool isolated)
    {
        isolatedProfile = isolated;
        if (!isolated) login = LoginStartup.Read();
        try {
            if (!File.Exists(PreferencesPath)) return;
            var saved = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferencesPath), Store.Json);
            if (saved != null) preferences = saved with {
                Running = saved.RestoreSites ? (saved.Running ?? []).Intersect(store.Items.Select(x => x.Id)).ToArray() : []
            };
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
            store.Log("读取启动与关闭设置失败，本次使用默认值");
        }
    }

    private void SetPreference(string field, JsonElement value)
    {
        if (field == "login") {
            string mode = value.GetString() ?? "";
            if (mode is not ("off" or "window" or "background")) throw new ArgumentException("未知的登录方式");
            // The user's Run entry is authoritative. Never register an isolated preview executable.
            if (!isolatedProfile) LoginStartup.Set(mode);
            login = mode;
            return;
        }
        var next = field switch {
            "closeToTray" => preferences with { CloseToTray = value.GetBoolean() },
            "restoreSites" => preferences with {
                RestoreSites = value.GetBoolean(), Running = value.GetBoolean() ? sites.Keys.ToArray() : []
            },
            _ => throw new ArgumentException("未知的应用设置")
        };
        Store.Write(PreferencesPath, next);
        preferences = next;
        runningPending = false;
        RefreshTray();
    }

    // Only explicit stops remove intent. App shutdown, restarts and transient failures do not.
    private bool Remember(string[] running)
    {
        if (!preferences.RestoreSites) return true;
        if (!preferences.Running.SequenceEqual(running)) {
            preferences = preferences with { Running = running };
            runningPending = true;
        }
        return FlushRunning();
    }

    // Retry the latest intent even when the next operation produces the same set of IDs.
    private bool FlushRunning()
    {
        if (!runningPending) return true;
        try {
            Store.Write(PreferencesPath, preferences);
            runningPending = false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            store.Log($"保存站点恢复记录失败：{e.GetType().Name}");
            return false;
        }
    }

    private async Task RestoreSitesAsync()
    {
        foreach (var id in preferences.Running) {
            // Release the manager between libraries; a user stop/delete takes priority over queued work.
            await Task.Yield();
            await gate.WaitAsync();
            try {
                if (closing || !preferences.RestoreSites) return;
                if (!preferences.Running.Contains(id)) continue;
                if (store.Items.FirstOrDefault(x => x.Id == id) is { } lib) await Start(lib, restoring:true);
            } catch (Exception ex) {
                if (closing) return;
                store.Log($"站点 {id} 恢复失败：{ex.GetBaseException().GetType().Name}");
            } finally { gate.Release(); }
        }
    }
}
