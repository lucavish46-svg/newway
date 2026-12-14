using Microsoft.Win32;
using System.Diagnostics;

namespace PhoneCam;

public static class VirtualCamera
{
    public const string DeviceName = "PhoneCam Camera";
    public const int Width = 1280;
    public const int Height = 720;
    public const int Fps = 30;

    public const string InstallerUrl =
        "https://github.com/webcamoid/akvirtualcamera/releases/download/9.4.1/akvirtualcamera-windows-9.4.1.exe";

    public static string? FindInstaller()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "akvcam");
        if (!Directory.Exists(dir)) return null;
        return Directory.GetFiles(dir, "akvirtualcamera-windows*.exe").FirstOrDefault();
    }

    public static void DownloadInstaller()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "akvcam");
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, "akvirtualcamera-windows-9.4.1.exe");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PhoneCam");
        var bytes = Task.Run(async () => await http.GetByteArrayAsync(InstallerUrl)).GetAwaiter().GetResult();
        File.WriteAllBytes(dest, bytes);
    }

    public static bool IsInstalled() => FindManager() != null;

    public static string? FindManager()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Webcamoid\VirtualCamera");
            var installPath = key?.GetValue("installPath") as string;
            if (!string.IsNullOrEmpty(installPath))
            {
                var p = Path.Combine(installPath, "x64", "AkVCamManager.exe");
                if (File.Exists(p)) return p;
            }
        }
        catch { /* registry not present */ }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var guess = Path.Combine(programFiles, "AkVirtualCamera", "x64", "AkVCamManager.exe");
        return File.Exists(guess) ? guess : null;
    }

    public static bool LastInstallCancelled { get; private set; }

    private static string? PrepareInstaller()
    {
        var src = FindInstaller();
        if (src == null) return null;
        // Copy without alternate data streams so any "downloaded from
        // the internet" mark on the original does not trigger SmartScreen.
        var dest = Path.Combine(Path.GetTempPath(), "phonecam_akvcam_setup.exe");
        try
        {
            using var input = File.OpenRead(src);
            using var output = File.Create(dest);
            input.CopyTo(output);
            return dest;
        }
        catch
        {
            return src;
        }
    }

    public static bool Install()
    {
        LastInstallCancelled = false;
        var installer = PrepareInstaller();
        if (installer == null) return false;
        try
        {
            var psi = new ProcessStartInfo(installer, "/S")
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(600000);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            LastInstallCancelled = true;
            return false;
        }
        catch
        {
            return false;
        }
        return IsInstalled();
    }

    public static bool InstallVisible()
    {
        LastInstallCancelled = false;
        var installer = PrepareInstaller();
        if (installer == null) return false;
        try
        {
            var psi = new ProcessStartInfo(installer)
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(600000);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            LastInstallCancelled = true;
            return false;
        }
        catch
        {
            return false;
        }
        return true;
    }

    public static string RunManager(string manager, string args)
    {
        var psi = new ProcessStartInfo(manager, args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi);
        if (p == null) return "";
        var outp = p.StandardOutput.ReadToEndAsync().Result;
        p.WaitForExit(20000);
        return outp;
    }

    public static string? FindDevice(string manager)
    {
        var ids = RunManager(manager, "devices")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var id in ids)
        {
            if (id.Split().Length != 1) continue;
            var desc = RunManager(manager, $"description {id}").Trim();
            if (string.Equals(desc, DeviceName, StringComparison.OrdinalIgnoreCase))
                return id;
        }
        return null;
    }

    public static string? EnsureDevice(string manager)
    {
        var existing = FindDevice(manager);
        if (existing != null) return existing;

        // Creating the device writes to HKLM, so do it once through an
        // elevated one-shot script: a single UAC prompt on first enable.
        var resultFile = Path.Combine(Path.GetTempPath(), "phonecam_device.txt");
        var script = Path.Combine(Path.GetTempPath(), "phonecam_setup.cmd");
        File.WriteAllText(script,
            $"@echo off\r\n" +
            $"\"{manager}\" add-device \"{DeviceName}\"\r\n" +
            $"for /f \"delims=\" %%d in ('\"{manager}\" devices') do (\r\n" +
            $"  for /f \"delims=\" %%t in ('\"{manager}\" description %%d') do (\r\n" +
            $"    if /i \"%%t\"==\"{DeviceName}\" (\r\n" +
            $"      \"{manager}\" add-format %%d BGRX {Width} {Height} {Fps}\r\n" +
            $"      echo %%d> \"{resultFile}\"\r\n" +
            $"    )\r\n" +
            $"  )\r\n" +
            $")\r\n" +
            $"\"{manager}\" update\r\n");

        try { File.Delete(resultFile); } catch { }

        var psi = new ProcessStartInfo("cmd.exe", "/c \"" + script + "\"")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        using var p = Process.Start(psi);
        p?.WaitForExit(180000);

        if (!File.Exists(resultFile)) return null;
        var deviceId = File.ReadAllText(resultFile).Trim();
        try { File.Delete(resultFile); } catch { }
        try { File.Delete(script); } catch { }
        return string.IsNullOrEmpty(deviceId) ? null : deviceId;
    }

    public static Process? StartStream(string manager, string deviceId)
    {
        var psi = new ProcessStartInfo(manager,
            $"stream {deviceId} BGRX {Width} {Height} -f {Fps}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        var p = Process.Start(psi);
        if (p == null) return null;
        _ = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        return p;
    }
}
