using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace PhoneCam;

public class MainForm : Form
{
    private const int FrameW = 1280;
    private const int FrameH = 720;

    private readonly TextBox txtUrl;
    private readonly Button btnStart;
    private readonly Button btnStop;
    private readonly Button btnUsb;
    private readonly Button btnCamera;
    private readonly Button btnPicture;
    private readonly Label lblStatus;
    private readonly PictureBox pic;

    private Process? ffmpeg;
    private Thread? reader;
    private Process? camProc;
    private volatile bool stopping;
    private volatile bool camStreaming;
    private string lastError = "";

    public MainForm()
    {
        Text = "PhoneCam — phone as PC webcam";
        ClientSize = new Size(1100, 640);
        StartPosition = FormStartPosition.CenterScreen;

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 44,
            Padding = new Padding(6),
            WrapContents = false,
        };

        txtUrl = new TextBox { Width = 300, Text = "rtsp://127.0.0.1:8554/" };
        btnStart = new Button { Text = "Start", Width = 65 };
        btnStop = new Button { Text = "Stop", Width = 60, Enabled = false };
        btnUsb = new Button { Text = "USB connect", Width = 105 };
        btnCamera = new Button { Text = "Virtual camera: OFF", Width = 150 };
        btnPicture = new Button { Text = "Save picture", Width = 105 };
        lblStatus = new Label { Text = "Idle", AutoSize = true, Padding = new Padding(8, 10, 0, 0) };

        top.Controls.AddRange(new Control[]
        {
            txtUrl, btnStart, btnStop, btnUsb, btnCamera, btnPicture, lblStatus
        });

        pic = new PictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Black,
        };

        Controls.Add(pic);
        Controls.Add(top);

        btnStart.Click += (_, _) => StartStream();
        btnStop.Click += (_, _) => StopStream();
        btnUsb.Click += (_, _) => UsbConnect();
        btnCamera.Click += (_, _) => ToggleCamera();
        btnPicture.Click += (_, _) => SavePicture();
        FormClosing += (_, _) => { StopCamera(); StopStream(); };
    }

    private void SetStatus(string text)
    {
        if (InvokeRequired) { BeginInvoke(() => lblStatus.Text = text); return; }
        lblStatus.Text = text;
    }

    private static string? FindTool(string dir, string exe)
    {
        var local = Path.Combine(AppContext.BaseDirectory, dir, exe);
        if (File.Exists(local)) return local;
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var d in pathDirs)
        {
            try { var p = Path.Combine(d.Trim(), exe); if (File.Exists(p)) return p; }
            catch { /* skip invalid path entries */ }
        }
        return null;
    }

    private static (int code, string output) RunTool(string exe, string args, int timeoutMs = 15000)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } }
        var sb = new StringBuilder();
        sb.AppendLine(outTask.Result);
        sb.Append(errTask.Result);
        return (p.HasExited ? p.ExitCode : -1, sb.ToString());
    }

    private void UsbConnect()
    {
        var adb = FindTool("adb", "adb.exe");
        if (adb == null)
        {
            MessageBox.Show(this, "adb.exe was not found.\nExpected next to PhoneCam.exe in an 'adb' folder,\nor installed on PATH.", "USB mode", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SetStatus("Looking for phone over USB…");
        RunTool(adb, "start-server");
        var (_, devices) = RunTool(adb, "devices");

        var listed = devices.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("List of devices"))
            .ToList();

        if (listed.Any(l => l.EndsWith("\tunauthorized")))
        {
            SetStatus("Phone found — tap ALLOW on the USB debugging popup");
            MessageBox.Show(this, "Your phone is connected but not trusted yet.\nLook at the phone screen and tap 'Allow' on the\nUSB debugging popup, then click 'USB connect' again.", "USB mode", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var connected = listed.Where(l => l.EndsWith("\tdevice")).ToList();
        if (connected.Count == 0)
        {
            SetStatus("No phone found — plug it in, enable USB debugging, allow the popup");
            MessageBox.Show(this, "No phone found over USB.\n\n1. Enable USB debugging (Settings > Developer options)\n2. Plug the cable in\n3. Tap 'Allow' on the phone if a popup appears\n4. Click 'USB connect' again", "USB mode", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var (_, fwd) = RunTool(adb, "forward tcp:8554 tcp:8554");
        if (!fwd.Contains("error", StringComparison.OrdinalIgnoreCase))
        {
            txtUrl.Text = "rtsp://127.0.0.1:8554/";
            SetStatus($"USB link ready ({connected.Count} phone) — press Start");
        }
        else
        {
            SetStatus("adb forward failed: " + fwd.Trim());
        }
    }

    private void StartStream()
    {
        var url = txtUrl.Text.Trim();
        if (!url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Enter an rtsp:// URL, e.g. rtsp://192.168.1.42:8554/", "PhoneCam", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var ffmpegExe = FindTool("ffmpeg", "ffmpeg.exe");
        if (ffmpegExe == null)
        {
            MessageBox.Show(this, "ffmpeg.exe was not found.\nExpected next to PhoneCam.exe in an 'ffmpeg' folder.", "PhoneCam", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        StopStream();

        var psi = new ProcessStartInfo(ffmpegExe)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        psi.ArgumentList.Add("-loglevel"); psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-rtsp_transport"); psi.ArgumentList.Add("tcp");
        psi.ArgumentList.Add("-probesize"); psi.ArgumentList.Add("32768");
        psi.ArgumentList.Add("-analyzeduration"); psi.ArgumentList.Add("0");
        psi.ArgumentList.Add("-fflags"); psi.ArgumentList.Add("nobuffer");
        psi.ArgumentList.Add("-flags"); psi.ArgumentList.Add("low_delay");
        psi.ArgumentList.Add("-avioflags"); psi.ArgumentList.Add("direct");
        psi.ArgumentList.Add("-max_delay"); psi.ArgumentList.Add("0");
        psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(url);
        psi.ArgumentList.Add("-an");
        psi.ArgumentList.Add("-fps_mode"); psi.ArgumentList.Add("passthrough");
        psi.ArgumentList.Add("-vf"); psi.ArgumentList.Add($"scale={FrameW}:{FrameH}");
        psi.ArgumentList.Add("-f"); psi.ArgumentList.Add("rawvideo");
        psi.ArgumentList.Add("-pix_fmt"); psi.ArgumentList.Add("bgra");
        psi.ArgumentList.Add("pipe:1");

        try { ffmpeg = Process.Start(psi); }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not start ffmpeg: " + ex.Message, "PhoneCam", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (ffmpeg == null) return;

        lastError = "";
        ffmpeg.ErrorDataReceived += (_, e) => { if (e.Data != null) lastError = e.Data; };
        ffmpeg.BeginErrorReadLine();

        stopping = false;
        btnStart.Enabled = false;
        btnStop.Enabled = true;
        SetStatus("Connecting to " + url + " …");

        var stdout = ffmpeg.StandardOutput.BaseStream;
        int frameSize = FrameW * FrameH * 4;
        var buffer = new byte[frameSize];

        reader = new Thread(() =>
        {
            try
            {
                while (!stopping)
                {
                    int read = 0;
                    while (read < frameSize && !stopping)
                    {
                        int n = stdout.Read(buffer, read, frameSize - read);
                        if (n <= 0) throw new IOException(lastError.Length > 0 ? lastError : "Stream ended");
                        read += n;
                    }
                    if (stopping) break;
                    ShowFrame(buffer);
                    if (camStreaming && camProc != null)
                    {
                        try
                        {
                            camProc.StandardInput.BaseStream.Write(buffer, 0, frameSize);
                            camProc.StandardInput.BaseStream.Flush();
                        }
                        catch
                        {
                            StopCamera();
                            SetStatus("Virtual camera stopped (no frames being sent)");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!stopping)
                    SetStatus("Stopped: " + ex.Message);
            }
            finally
            {
                if (!stopping) StopStreamUi();
            }
        });
        reader.IsBackground = true;
        reader.Start();
    }

    private void ShowFrame(byte[] buffer)
    {
        using var bmp = new Bitmap(FrameW, FrameH, PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, FrameW, FrameH);
        var bd = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < FrameH; y++)
                Marshal.Copy(buffer, y * FrameW * 4, bd.Scan0 + y * bd.Stride, FrameW * 4);
        }
        finally { bmp.UnlockBits(bd); }

        var snapshot = (Bitmap)bmp.Clone();
        if (InvokeRequired) BeginInvoke(() => { pic.Image?.Dispose(); pic.Image = snapshot; SetStatus("Live"); });
        else { pic.Image?.Dispose(); pic.Image = snapshot; SetStatus("Live"); }
    }

    private void SavePicture()
    {
        var img = pic.Image;
        if (img == null)
        {
            SetStatus("Nothing to save — press Start first");
            return;
        }
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PhoneCam");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"PhoneCam_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        img.Save(path, ImageFormat.Png);
        SetStatus("Saved: " + path);
    }

    private void ToggleCamera()
    {
        if (camStreaming)
        {
            StopCamera();
            SetStatus("Virtual camera off");
            return;
        }

        var manager = VirtualCamera.FindManager();
        if (manager == null)
        {
            if (VirtualCamera.FindInstaller() == null)
            {
                MessageBox.Show(this, "The virtual camera driver installer was not found.\nExpected next to PhoneCam.exe in an 'akvcam' folder.", "Virtual camera", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var choice = MessageBox.Show(this,
                "The virtual camera driver is not installed yet.\nInstall it now? (one time, needs admin approval)",
                "Virtual camera", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (choice != DialogResult.OK) return;
            SetStatus("Installing virtual camera driver…");
            if (!VirtualCamera.Install())
            {
                SetStatus("Driver install failed or was cancelled");
                return;
            }
            manager = VirtualCamera.FindManager();
            if (manager == null)
            {
                SetStatus("Driver installed but not detected — restart PhoneCam");
                return;
            }
        }

        SetStatus("Preparing virtual camera…");
        var deviceId = VirtualCamera.EnsureDevice(manager);
        if (deviceId == null)
        {
            SetStatus("Could not create the virtual camera device (cancelled or blocked)");
            return;
        }

        camProc = VirtualCamera.StartStream(manager, deviceId);
        if (camProc == null)
        {
            SetStatus("Could not start the camera stream");
            return;
        }

        camStreaming = true;
        btnCamera.Text = "Virtual camera: ON";
        SetStatus("Live — apps can now select the 'PhoneCam Camera' webcam");
    }

    private void StopCamera()
    {
        camStreaming = false;
        try
        {
            if (camProc != null && !camProc.HasExited)
            {
                try { camProc.StandardInput.Close(); } catch { }
                if (!camProc.WaitForExit(2000)) camProc.Kill();
            }
        }
        catch { }
        try { camProc?.Dispose(); } catch { }
        camProc = null;
        btnCamera.Text = "Virtual camera: OFF";
    }

    private void StopStreamUi()
    {
        if (InvokeRequired) BeginInvoke(() => { btnStart.Enabled = true; btnStop.Enabled = false; });
        else { btnStart.Enabled = true; btnStop.Enabled = false; }
    }

    private void StopStream()
    {
        StopCamera();
        stopping = true;
        try { if (ffmpeg != null && !ffmpeg.HasExited) ffmpeg.Kill(true); } catch { }
        try { ffmpeg?.Dispose(); } catch { }
        ffmpeg = null;
        reader = null;
        btnStart.Enabled = true;
        btnStop.Enabled = false;
    }
}
