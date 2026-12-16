using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modbot.Overlay.OpenVr;

/// <summary>
/// Puts Modbot in SteamVR's app list: writes the app file (a <c>.vrmanifest</c>), hands SteamVR its
/// path and tells SteamVR this process is that app. It does not set Modbot to start with SteamVR.
/// </summary>
/// <remarks>
/// The fields are the ones OVR Advanced Settings ships in its own <c>manifest.vrmanifest</c>, plus
/// <c>image_path</c>, and without the Linux program path.
/// </remarks>
internal static class AppManifest
{
    /// <summary>SteamVR remembers the app by this string, so it never changes.</summary>
    internal const string AppKey = "moe.bin.modbot";

    /// <summary>The app file's text.</summary>
    /// <param name="programFile">The program SteamVR would start for this app.</param>
    /// <param name="pictureFile">The app's picture, or null for none.</param>
    internal static string Text(string programFile, string? pictureFile)
    {
        var app = new JsonObject
        {
            ["app_key"] = AppKey,
            ["launch_type"] = "binary",
            ["binary_path_windows"] = programFile,
            ["is_dashboard_overlay"] = true,
            ["strings"] = new JsonObject
            {
                ["en_us"] = new JsonObject
                {
                    ["name"] = OpenVrDashboardRuntime.DashboardName,
                    ["description"] = "Modbot Overlay",
                },
            },
        };

        if (pictureFile is not null)
            app["image_path"] = pictureFile;

        var file = new JsonObject
        {
            ["source"] = "builtin",
            ["applications"] = new JsonArray(app),
        };

        return file.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Writes the file, adds it to SteamVR's app list if Modbot is not there, and identifies this
    /// process as it. Every answer goes into <paramref name="report"/> by name. Nothing is thrown:
    /// the tab is tried whatever happens here.
    /// </summary>
    internal static unsafe void Register(
        OpenVrSession session,
        string manifestFile,
        string programFile,
        string? pictureFile,
        List<string> report)
    {
        try
        {
            var table = (nint*)session.ApplicationsTable(out var interfaceError);
            if (table == null)
            {
                report.Add($"SteamVR app list: no {OpenVrInterop.ApplicationsInterfaceVersion} ({interfaceError}), Modbot was not added");
                return;
            }

            var path = Path.GetFullPath(manifestFile);

            // Written again at every start: the program may have moved since SteamVR was told. A
            // failed write does not stop the rest: SteamVR may already have the app, and this
            // process still has to be identified as it.
            try
            {
                if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
                    Directory.CreateDirectory(folder);

                File.WriteAllText(path, Text(programFile, pictureFile is null ? null : Path.GetFullPath(pictureFile)));
            }
            catch (Exception ex)
            {
                report.Add($"SteamVR app list: the app file could not be written ({ex.GetType().Name}: {ex.Message})");
            }

            fixed (byte* key = Encoding.UTF8.GetBytes(AppKey + "\0"))
            fixed (byte* file = Encoding.UTF8.GetBytes(path + "\0"))
            {
                var installed = ((delegate* unmanaged[Stdcall]<byte*, byte>)table[ApplicationSlot.IsApplicationInstalled])(key) != 0;
                report.Add($"IsApplicationInstalled {AppKey} answered {(installed ? "yes" : "no")}");

                if (!installed)
                {
                    // Not temporary, so SteamVR remembers it after it closes.
                    var added = ((delegate* unmanaged[Stdcall]<byte*, byte, int>)table[ApplicationSlot.AddApplicationManifest])(file, 0);
                    report.Add($"AddApplicationManifest answered {OpenVrInterop.ApplicationAnswer(added)}");
                }

                // Process 0 is the calling one.
                var identified = ((delegate* unmanaged[Stdcall]<uint, byte*, int>)table[ApplicationSlot.IdentifyApplication])(0, key);
                report.Add($"IdentifyApplication answered {OpenVrInterop.ApplicationAnswer(identified)}");
            }
        }
        catch (Exception ex)
        {
            report.Add($"SteamVR app list: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
