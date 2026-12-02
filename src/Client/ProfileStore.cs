// SPDX-License-Identifier: MIT
// profiles.json in the mod's data folder: read once at the start, written after every change (to a temporary file,
// then moved over the old one, so a crash never leaves half a file). A file that is not ours or cannot be read is
// kept beside as profiles.json.bad and the built-ins start again. No Kiln calls; the tick thread calls it, and since
// 0.2.22 the writes after a change (SaveLater) happen on a background writer.
namespace KilnAutoLoot.Client;

internal sealed class ProfileStore(string directory)
{
    public const string FileName = "profiles.json";

    public string FilePath => Path.Combine(directory, FileName);

    /// <summary>The book from the file; when there is none (the first start) or it is unusable, the seeded one, and
    /// <paramref name="seeded"/> is true (the caller saves it).</summary>
    public ProfileBook Load(Core.PersonalSettings inUse, string mineName, out bool seeded, out string? problem)
    {
        problem = null;
        seeded = false;
        string? text = null;
        try
        {
            if (File.Exists(FilePath)) text = File.ReadAllText(FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"{FileName} cannot be read: {e.Message}";
        }
        if (text is not null && ProfileBook.FromJson(text) is { } book) return book;
        if (text is not null)
        {
            problem = $"{FileName} is not a profile file of this mod; kept as {FileName}.bad";
            try
            {
                File.Copy(FilePath, FilePath + ".bad", overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem += $" (could not copy it: {e.Message})";
            }
        }
        seeded = true;
        return ProfileBook.Seed(inUse, mineName);
    }

    /// <summary>Writes the book now; null when it worked, else why not.</summary>
    public string? Save(ProfileBook book) => Write(book.ToJson());

    private string? Write(string json)
    {
        var tmp = FilePath + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, overwrite: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    // ---- 0.2.22: written off the tick thread. HadToRegister's hosted game (2026-12-02) spent 129 ms in one server step
    // on F9; the profile file's write and rename were part of it, on a disk where Kiln's own small writes took seconds.

    private readonly object _gate = new();
    private string? _pending;
    private Action<string?>? _done;
    private bool _writing;

    /// <summary>Tests: runs on the writer before each background write (a disk that takes its time).</summary>
    internal Action? BeforeWrite { get; set; }

    /// <summary>The book as it is now (made into text here, on the caller's thread) is written by a background
    /// writer, as <see cref="Save"/> does; a newer book replaces one that is still waiting, so the file ends with the
    /// last. <paramref name="done"/> gets Save's answer, on the writer's thread.</summary>
    public void SaveLater(ProfileBook book, Action<string?> done)
    {
        var json = book.ToJson();
        lock (_gate)
        {
            _pending = json;
            _done = done;
            if (_writing) return;
            _writing = true;
        }
        Task.Run(Drain);
    }

    private void Drain()
    {
        while (true)
        {
            string json;
            Action<string?> done;
            lock (_gate)
            {
                if (_pending is null || _done is null)
                {
                    _writing = false;
                    Monitor.PulseAll(_gate);
                    return;
                }
                json = _pending;
                done = _done;
                _pending = null;
            }
            string? error;
            try
            {
                BeforeWrite?.Invoke();
                error = Write(json);
            }
            catch (Exception e) { error = e.Message; }   // never leave the writer marked busy
            try { done(error); }
            catch (Exception) { }
        }
    }

    /// <summary>Waits until every book handed to <see cref="SaveLater"/> is written, at most
    /// <paramref name="timeoutMs"/>; false when the writer is still busy then.</summary>
    public bool Flush(int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        lock (_gate)
        {
            while (_writing)
            {
                var left = deadline - Environment.TickCount64;
                if (left <= 0) return false;
                Monitor.Wait(_gate, (int)left);
            }
            return true;
        }
    }
}
