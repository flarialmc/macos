using System;
using System.IO;
using System.Text.Json.Nodes;

namespace Flarial.Runtime.Linux.Prefix;

/// <summary>
/// Migrates a newer Xbox refresh token from the old GDK shim to the launcher.
/// </summary>
static class XgrAuthBridge
{
    const string ClientId = "0000000048183522";

    static string AuthFile => Path.Combine(Paths.Prefix, "drive_c", "users", Paths.WineUser, "AppData", "Roaming", "xgr", "auth.json");

    /// <summary>Adopt an Xbox token the old shim rotated after the launcher last saved its own.</summary>
    public static void PullFromGame()
    {
        try
        {
            if (!File.Exists(AuthFile)) return;
            var o = Json.ReadObject(AuthFile);
            if (o["client_id"]?.GetValue<string>() != ClientId || o["msa_refresh_token"]?.GetValue<string>() is not { Length: > 0 } rt) return;
            if (File.Exists(Paths.MsaToken) && File.GetLastWriteTimeUtc(Paths.MsaToken) >= File.GetLastWriteTimeUtc(AuthFile)) return;
            if (Json.Field(Paths.MsaToken, "refresh_token") == rt) return;
            Json.WriteSecret(Paths.MsaToken, new JsonObject { ["refresh_token"] = rt, ["obtained"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }.ToJsonString(new() { WriteIndented = true }) + "\n");
        }
        catch { }
    }
}
