using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace PhoneCam;

public class AudioRouter
{
    public const string CableMarker = "CABLE Input";
    public const string CableDownloadUrl = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack43.zip";
    public const string CableManualPage = "https://vb-audio.com/Cable/";

    private const int Rate = 48000;
    private const int Channels = 2;

    private Process? ffmpeg;
    private Thread? reader;
    private WasapiOut? output;
    private BufferedWaveProvider? buffered;
    private volatile bool stopping;
    private string lastError = "";

    public bool Running => ffmpeg != null && !ffmpeg.HasExited && reader is { IsAlive: true };

    public static bool IsCableInstalled()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                if (d.FriendlyName.Contains(CableMarker, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch { /* audio stack unavailable */ }
        return false;
    }

    public void Start(string url, string ffmpegExe, Action<string> status, Action<string> failed)
    {
        Stop();
        lastError = "";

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
        psi.ArgumentList.Add("-vn");
        psi.ArgumentList.Add("-f"); psi.ArgumentList.Add("s16le");
        psi.ArgumentList.Add("-ar"); psi.ArgumentList.Add(Rate.ToString());
        psi.ArgumentList.Add("-ac"); psi.ArgumentList.Add(Channels.ToString());
        psi.ArgumentList.Add("pipe:1");

        try { ffmpeg = Process.Start(psi); }
        catch (Exception ex) { failed("Could not start audio: " + ex.Message); return; }
        if (ffmpeg == null) return;

        ffmpeg.ErrorDataReceived += (_, e) => { if (e.Data != null) lastError = e.Data; };
        ffmpeg.BeginErrorReadLine();

        MMDevice? cable = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            cable = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                .FirstOrDefault(d => d.FriendlyName.Contains(CableMarker, StringComparison.OrdinalIgnoreCase));
        }
        catch { }
        if (cable == null)
        {
            Stop();
            failed("VB-Cable not found — install it, restart the PC, then try again");
            return;
        }

        buffered = new BufferedWaveProvider(new WaveFormat(Rate, 16, Channels))
        {
            BufferDuration = TimeSpan.FromMilliseconds(500),
            DiscardOnBufferOverflow = true,
        };

        try
        {
            output = new WasapiOut(cable, AudioClientShareMode.Shared, true, 80);
            output.Init(buffered);
            output.Play();
        }
        catch (Exception ex)
        {
            Stop();
            failed("Could not open the virtual microphone: " + ex.Message);
            return;
        }

        var stdout = ffmpeg.StandardOutput.BaseStream;
        var sink = buffered;
        stopping = false;
        reader = new Thread(() =>
        {
            var chunk = new byte[Rate / 10 * Channels * 2];
            try
            {
                while (!stopping)
                {
                    int read = 0;
                    while (read < chunk.Length && !stopping)
                    {
                        int n = stdout.Read(chunk, read, chunk.Length - read);
                        if (n <= 0) throw new IOException(lastError.Length > 0 ? lastError : "Audio stream ended");
                        read += n;
                    }
                    if (stopping) break;
                    if (sink.BufferedDuration.TotalMilliseconds > 450) sink.ClearBuffer();
                    sink.AddSamples(chunk, 0, read);
                }
            }
            catch (Exception ex)
            {
                if (!stopping) failed("Phone mic stopped: " + ex.Message);
            }
        });
        reader.IsBackground = true;
        reader.Start();
        status("Phone audio is live on the virtual mic");
    }

    public void Stop()
    {
        stopping = true;
        try { if (ffmpeg != null && !ffmpeg.HasExited) ffmpeg.Kill(true); } catch { }
        try { output?.Stop(); } catch { }
        try { output?.Dispose(); } catch { }
        output = null;
        buffered = null;
        try { ffmpeg?.Dispose(); } catch { }
        ffmpeg = null;
    }
}
