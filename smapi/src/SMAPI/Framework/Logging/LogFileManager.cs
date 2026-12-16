using System;
using System.IO;
using System.Text;
using System.Threading;

namespace StardewModdingAPI.Framework.Logging;

/// <summary>Manages reading and writing to log file.</summary>
/// <remarks>
///   Switch 2: the lines are written by a thread of its own. Each write to the SD card takes a while,
///   and the thread which logged a line used to wait for it: 14–37% of the main thread's time while a
///   save was loading. The thread writes as soon as there's anything to write, so the file is only
///   ever a moment behind; <see cref="Flush"/> waits for it (errors do, see <see cref="Monitor"/>).
/// </remarks>
internal class LogFileManager : IDisposable
{
    /*********
    ** Fields
    *********/
    /// <summary>The underlying stream writer.</summary>
    private readonly StreamWriter Stream;

    /// <summary>The text not handed to the writer thread yet.</summary>
    private StringBuilder Pending = new();

    /// <summary>The lock for the fields in this class.</summary>
    private readonly object Lock = new();

    /// <summary>The number of lines logged, and how many of those are in the file.</summary>
    private long Logged, Written;

    /// <summary>Whether the log file is being closed, or the writer thread has ended.</summary>
    private bool IsClosing, IsEnded;

    /// <summary>The thread which writes the file.</summary>
    private readonly Thread Writer;


    /*********
    ** Accessors
    *********/
    /// <summary>The full path to the log file being written.</summary>
    public string Path { get; }


    /*********
    ** Public methods
    *********/
    /// <summary>Construct an instance.</summary>
    /// <param name="path">The log file to write.</param>
    public LogFileManager(string path)
    {
        this.Path = path;

        // create log directory if needed
        string? logDir = System.IO.Path.GetDirectoryName(path);
        if (logDir == null)
            throw new ArgumentException($"The log path '{path}' is not valid.");
        Directory.CreateDirectory(logDir);

        // open log file stream
        this.Stream = new StreamWriter(path, append: false);
        this.Writer = new Thread(this.WriteLoop) { IsBackground = true, Name = "SMAPI log" };
        this.Writer.Start();
    }

    /// <summary>Write a message to the log.</summary>
    /// <param name="message">The message to log.</param>
    public void WriteLine(string message)
    {
        // always use Windows-style line endings for convenience
        // (Linux/macOS editors are fine with them, Windows editors often require them)
        lock (this.Lock)
        {
            if (this.IsClosing || this.IsEnded)
                return;
            this.Pending.Append(message).Append("\r\n");
            this.Logged++;
            System.Threading.Monitor.PulseAll(this.Lock);
        }
    }

    /// <summary>Wait until everything logged so far is in the file.</summary>
    public void Flush()
    {
        lock (this.Lock)
        {
            long target = this.Logged;
            while (this.Written < target && !this.IsEnded)
                System.Threading.Monitor.Wait(this.Lock);
        }
    }

    /// <summary>Release all resources.</summary>
    public void Dispose()
    {
        lock (this.Lock)
        {
            this.IsClosing = true;
            System.Threading.Monitor.PulseAll(this.Lock);
        }
        this.Writer.Join();
    }


    /*********
    ** Private methods
    *********/
    /// <summary>Write the logged text to the file until it's closed.</summary>
    private void WriteLoop()
    {
        StringBuilder text = new();
        try
        {
            while (true)
            {
                long logged;
                lock (this.Lock)
                {
                    while (this.Pending.Length == 0 && !this.IsClosing)
                        System.Threading.Monitor.Wait(this.Lock);
                    if (this.Pending.Length == 0)
                        break;
                    (text, this.Pending) = (this.Pending, text);
                    logged = this.Logged;
                }

                this.Stream.Write(text);
                this.Stream.Flush();
                text.Clear();

                lock (this.Lock)
                {
                    this.Written = logged;
                    System.Threading.Monitor.PulseAll(this.Lock);
                }
            }
            this.Stream.Dispose();
        }
        catch (Exception ex)
        {
            // e.g. the SD card is full; the game can go on without a log
            Console.Error.WriteLine($"SMAPI can't write its log file any more: {ex.Message}");
        }
        finally
        {
            lock (this.Lock)
            {
                this.IsEnded = true;
                this.Pending.Clear();
                System.Threading.Monitor.PulseAll(this.Lock);
            }
        }
    }
}
