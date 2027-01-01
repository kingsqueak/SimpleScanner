// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using SimpleScanner.Radio;
using SimpleScanner.Radio.SdrPlay;
using SimpleScanner.Remote;

namespace SimpleScanner.Tests;

/// <summary>
/// Step 3: the parent's helper lifecycle, generation tokens, waiters and USB serial fail-closed rules.
/// </summary>
[Collection(AloneTests.Name)]
public class RemoteLifecycleTests
{
    private static bool Wait(Func<bool> condition, double seconds)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (condition()) return true;
            Thread.Sleep(5);
        }
        return condition();
    }

    // Real helpers (ReceiverHost over pipes) for normal new helpers, with a serial so restarts are testable.
    private sealed class Helpers
    {
        public readonly List<(HelperSpec Spec, FakeSource Source, Receiver Real, AnonymousPipeServerStream Up, Thread Thread, Action<string>? Ask)> Started = [];
        public bool UnknownSerial;

        public (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            var down = new AnonymousPipeServerStream(PipeDirection.Out);
            var downEnd = new AnonymousPipeClientStream(PipeDirection.In, down.ClientSafePipeHandle);
            var up = new AnonymousPipeServerStream(PipeDirection.Out);
            var upEnd = new AnonymousPipeClientStream(PipeDirection.In, up.ClientSafePipeHandle);
            var source = new FakeSource { Family = spec.Family };
            if (UnknownSerial)
            {
                source.Serial = null;
                source.Radio = null;
            }
            else
            {
                string serial = spec.Serial ?? "FAKE";
                source.Serial = serial;
                source.Radio = new RadioInfo("fake", serial, spec.Family);
            }
            var real = new Receiver(source, playAudio: false, sampleRate: RadioFamilies.RateFor(spec.Family, spec.SampleRate));
            int index;
            lock (Started) index = Started.Count;
            var thread = new Thread(() =>
            {
                ReceiverHost.Run(real, downEnd, up,
                    handOver: ask => { lock (Started) Started[index] = Started[index] with { Ask = ask }; },
                    exit: () => { real.Stop(); up.Dispose(); });
                up.Dispose();
            }) { IsBackground = true };
            lock (Started) Started.Add((spec, source, real, up, thread, null));
            thread.Start();
            return (down, upEnd, () => thread.Join(3000));
        }

        public void AskForNewOne(int index, string why = "stopped sending samples (test)")
        {
            Assert.True(Wait(() =>
            {
                lock (Started) return Started[index].Ask is not null;
            }, 2));
            Action<string>? ask;
            lock (Started) ask = Started[index].Ask;
            ask!(why);
        }
    }

    // A helper that sends status reports (or one and then silence) but never answers a parent message.
    private static (Stream, Stream, Action?) WedgedHelper(string serial, bool keepReporting, bool running)
    {
        var down = new AnonymousPipeServerStream(PipeDirection.Out);
        var downEnd = new AnonymousPipeClientStream(PipeDirection.In, down.ClientSafePipeHandle);
        var up = new AnonymousPipeServerStream(PipeDirection.Out);
        var upEnd = new AnonymousPipeClientStream(PipeDirection.In, up.ClientSafePipeHandle);
        var stop = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                using var writer = new StreamWriter(up, new UTF8Encoding(false)) { AutoFlush = true };
                string line = JsonSerializer.Serialize(new WireMessage
                {
                    Op = "status",
                    Status = new ReceiverStatus { IsRunning = running, RadioModel = "fake", RadioSerial = serial },
                }, WireMessage.Json);
                if (keepReporting)
                {
                    while (!stop.IsSet)
                    {
                        lock (writer) writer.WriteLine(line);
                        Thread.Sleep(25);
                    }
                }
                else
                {
                    lock (writer) writer.WriteLine(line);
                    stop.Wait();
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }) { IsBackground = true };
        thread.Start();
        return (down, upEnd, () =>
        {
            stop.Set();
            thread.Join(2000);
            try { up.Dispose(); } catch (IOException) { }
            try { downEnd.Dispose(); } catch (IOException) { }
        });
    }

    private sealed class FailingWriteStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("broken pipe");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("broken pipe");
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class BlockingReadStream : Stream
    {
        private readonly ManualResetEventSlim _open = new();
        public void Release() => _open.Set();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            _open.Wait();
            return 0;
        }
        public override int Read(Span<byte> buffer)
        {
            _open.Wait();
            return 0;
        }
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    [Fact]
    public void AnInFlightRestartCannotOverlapAReplacement()
    {
        var helpers = new Helpers();
        var order = new List<string>();
        (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            int index;
            lock (helpers.Started) index = helpers.Started.Count;
            var (to, from, closed) = helpers.Launch(spec);
            lock (order) order.Add($"launch {index}");
            return (to, from, () =>
            {
                closed?.Invoke();
                lock (order) order.Add($"closed {index}");
            });
        }
        var replugEntered = new ManualResetEventSlim();
        var releaseReplug = new ManualResetEventSlim();
        try
        {
            using var rx = new RemoteReceiver(Launch, null, new HelperSpec("A", RadioFamily.SdrPlay, null), false, serial =>
            {
                Assert.Equal("A", serial);
                replugEntered.Set();
                Assert.True(releaseReplug.Wait(5000));
            });
            Assert.True(rx.WaitForFirstReport(5000));
            rx.Start();
            Assert.True(Wait(() => helpers.Started.Count == 1 && helpers.Started[0].Real.IsRunning, 2));
            helpers.AskForNewOne(0);
            Assert.True(replugEntered.Wait(2000), "the restart did not reach USB replug");
            lock (order) Assert.Equal(["launch 0", "closed 0"], order);
            Assert.Single(helpers.Started);

            Exception? startError = null;
            var starting = new Thread(() =>
            {
                try { rx.Start(); } catch (Exception e) { startError = e; }
            }) { IsBackground = true };
            starting.Start();
            Thread.Sleep(150);
            Assert.False(starting.Join(50), "Start overlapped the in-flight restart");
            Assert.Single(helpers.Started);

            releaseReplug.Set();
            Assert.True(starting.Join(10000), "Start did not finish after the restart");
            Assert.Null(startError);
            Assert.True(Wait(() => helpers.Started.Count == 2 && helpers.Started[1].Real.IsRunning, 5), "the replacement helper is not running");
            Assert.Equal(2, helpers.Started.Count);
            Assert.True(helpers.Started[0].Thread.Join(2000), "the old helper was not reaped");
            Assert.False(helpers.Started[0].Real.IsRunning);
            Assert.True(helpers.Started[1].Real.IsRunning);
            Assert.True(rx.IsRunning);
            lock (order) Assert.Equal(["launch 0", "closed 0", "launch 1"], order);
        }
        finally
        {
            releaseReplug.Set();
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }

    [Fact]
    public void DisposingDuringAnInFlightRestartLaunchesNoReplacement()
    {
        var helpers = new Helpers();
        var order = new List<string>();
        (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            int index;
            lock (helpers.Started) index = helpers.Started.Count;
            var (to, from, closed) = helpers.Launch(spec);
            lock (order) order.Add($"launch {index}");
            return (to, from, () =>
            {
                closed?.Invoke();
                lock (order) order.Add($"closed {index}");
            });
        }
        var replugEntered = new ManualResetEventSlim();
        var releaseReplug = new ManualResetEventSlim();
        try
        {
            var rx = new RemoteReceiver(Launch, null, new HelperSpec("A", RadioFamily.SdrPlay, null), false, _ =>
            {
                replugEntered.Set();
                Assert.True(releaseReplug.Wait(5000));
            });
            Assert.True(rx.WaitForFirstReport(5000));
            rx.Start();
            Assert.True(Wait(() => helpers.Started.Count == 1 && helpers.Started[0].Real.IsRunning, 2));
            helpers.AskForNewOne(0);
            Assert.True(replugEntered.Wait(2000), "the restart did not reach USB replug");

            Exception? disposeError = null;
            var disposing = new Thread(() =>
            {
                try { rx.Dispose(); } catch (Exception e) { disposeError = e; }
            }) { IsBackground = true };
            disposing.Start();
            Thread.Sleep(150);
            Assert.False(disposing.Join(50), "Dispose did not wait for the in-flight restart");
            releaseReplug.Set();
            Assert.True(disposing.Join(5000), "Dispose did not finish");
            Assert.Null(disposeError);
            Assert.Single(helpers.Started);
            lock (order) Assert.Equal(["launch 0", "closed 0"], order);
            Assert.Equal("Disposed", rx.HelperStateForTest);
            Assert.True(helpers.Started[0].Thread.Join(2000), "the old helper was not reaped");
        }
        finally
        {
            releaseReplug.Set();
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }

    [Fact]
    public void ReplacingAHelperFailsAnOldGenerationsWaiterPromptly()
    {
        var helpers = new Helpers();
        int launches = 0;
        (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            if (Interlocked.Increment(ref launches) == 1) return WedgedHelper("A", keepReporting: true, running: false);
            return helpers.Launch(spec);
        }
        try
        {
            using var rx = new RemoteReceiver(Launch, () => [], new HelperSpec("A", RadioFamily.SdrPlay, null), changeable: true, _ => { });
            Assert.True(rx.WaitForFirstReport(5000));
            ScanChannel? avoided = null;
            Exception? avoidError = null;
            var avoiding = new Thread(() =>
            {
                try { avoided = rx.AvoidChannel(); } catch (Exception e) { avoidError = e; }
            }) { IsBackground = true };
            avoiding.Start();
            Thread.Sleep(100);
            rx.Source.Serial = "B";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            rx.Start();
            Assert.True(avoiding.Join(1000), "the old generation's Avoid waited for its timeout");
            Assert.Null(avoided);
            Assert.Null(avoidError);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Start took {sw.Elapsed}");
            Assert.True(Wait(() => helpers.Started.Count == 1 && helpers.Started[0].Real.IsRunning, 3));
            Assert.Equal("B", rx.Source.Serial);
        }
        finally
        {
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }

    [Fact]
    public void DisposingFailsAnOldGenerationsWaiterPromptly()
    {
        var fake = WedgedHelper("A", keepReporting: true, running: true);
        var rx = new RemoteReceiver(_ => fake, null, new HelperSpec("A", RadioFamily.SdrPlay, null), false, _ => { });
        Assert.True(rx.WaitForFirstReport(5000));
        ScanChannel? avoided = null;
        Exception? avoidError = null;
        var avoiding = new Thread(() =>
        {
            try { avoided = rx.AvoidChannel(); } catch (Exception e) { avoidError = e; }
        }) { IsBackground = true };
        avoiding.Start();
        Thread.Sleep(100);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        rx.Dispose();
        Assert.True(avoiding.Join(1000), "the old generation's Avoid waited for its timeout");
        Assert.Null(avoided);
        Assert.Null(avoidError);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Dispose took {sw.Elapsed}");
    }

    [Fact]
    public void ASendFailureFailsTheAskPromptly()
    {
        var read = new BlockingReadStream();
        var rx = new RemoteReceiver(new FailingWriteStream(), read);
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.Throws<InvalidOperationException>(() => rx.Start());
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Start waited {sw.Elapsed} on a failed send");
            Assert.False(rx.IsRunning);
        }
        finally
        {
            rx.Dispose();
            read.Release();
        }
    }

    [Fact]
    public void AHelperThatStopsAnsweringPingsIsTimedOutAndReplaced()
    {
        var helpers = new Helpers();
        int launches = 0;
        (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            if (Interlocked.Increment(ref launches) == 1) return WedgedHelper("W", keepReporting: true, running: true);
            return helpers.Launch(spec);
        }
        try
        {
            using var rx = new RemoteReceiver(Launch, () => [], new HelperSpec("W", RadioFamily.SdrPlay, null), false, _ => { });
            rx.HeartbeatTimeoutMs = 300;
            rx.HeartbeatIntervalMs = 50;
            string? told = null;
            rx.Failed += why => told = why;
            Assert.True(rx.WaitForFirstReport(5000));
            Assert.True(Wait(() => told is not null, 3), "the wedged helper was not noticed");
            Assert.Contains("stopped answering", told);
            Assert.True(Wait(() => rx.HelperStateForTest == "None", 2));
            Assert.False(rx.IsRunning);

            rx.Start();
            Assert.True(Wait(() => helpers.Started.Count == 1 && helpers.Started[0].Real.IsRunning, 5), "the wedged helper was not replaced");
            Assert.Equal(2, launches);
            Assert.True(rx.IsRunning);
        }
        finally
        {
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }

    [Fact]
    public void ASilentHelperIsTimedOutAndReplaced()
    {
        var helpers = new Helpers();
        int launches = 0;
        (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            if (Interlocked.Increment(ref launches) == 1) return WedgedHelper("S", keepReporting: false, running: true);
            return helpers.Launch(spec);
        }
        try
        {
            using var rx = new RemoteReceiver(Launch, () => [], new HelperSpec("S", RadioFamily.SdrPlay, null), false, _ => { });
            rx.HeartbeatTimeoutMs = 300;
            rx.HeartbeatIntervalMs = 50;
            string? told = null;
            rx.Failed += why => told = why;
            Assert.True(rx.WaitForFirstReport(5000));
            Assert.True(Wait(() => told is not null, 3), "the silent helper was not noticed");
            Assert.Contains("stopped answering", told);
            Assert.False(rx.IsRunning);

            rx.Start();
            Assert.True(Wait(() => helpers.Started.Count == 1 && helpers.Started[0].Real.IsRunning, 5), "the silent helper was not replaced");
            Assert.Equal(2, launches);
            Assert.True(rx.IsRunning);
        }
        finally
        {
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }

    [Fact]
    public void RestartDebounceResetsForAnotherRadio()
    {
        var helpers = new Helpers();
        try
        {
            using var rx = new RemoteReceiver(helpers.Launch, () => [], new HelperSpec("A", RadioFamily.SdrPlay, null), changeable: true, _ => { });
            Assert.True(rx.WaitForFirstReport(5000));
            rx.Start();
            Assert.True(Wait(() => helpers.Started.Count == 1 && helpers.Started[0].Real.IsRunning, 2));

            helpers.AskForNewOne(0);
            Assert.True(Wait(() => helpers.Started.Count == 2 && helpers.Started[1].Real.IsRunning, 10), "the first radio did not restart");

            rx.Source.Serial = "B";
            rx.Stop();
            rx.Start();
            Assert.True(Wait(() => helpers.Started.Count == 3 && helpers.Started[2].Real.IsRunning, 10), "the second radio did not start");
            Assert.Equal("B", helpers.Started[2].Spec.Serial);

            string? told = null;
            rx.Failed += why => told = why;
            helpers.AskForNewOne(2);
            Assert.True(Wait(() => helpers.Started.Count == 4 && helpers.Started[3].Real.IsRunning, 10), "the second radio's first restart was debounced against the first radio");
            Assert.Equal("B", helpers.Started[3].Spec.Serial);
            Assert.Null(told);
        }
        finally
        {
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }

    [Fact]
    public void UsbReplugRefusesAnUnknownSerial()
    {
        Assert.Equal(UsbReplug.State.Unknown, UsbReplug.StateOf(null));
        Assert.Equal(UsbReplug.State.Unknown, UsbReplug.StateOf(""));
        Assert.Equal(UsbReplug.State.Unknown, UsbReplug.StateOf("   "));
        Assert.Equal(UsbReplug.State.Unknown, UsbReplug.WaitFor("", TimeSpan.FromMilliseconds(100), UsbReplug.State.Free));
        var (done, how) = UsbReplug.Replug(null, TimeSpan.FromSeconds(1));
        Assert.False(done);
        Assert.Contains("serial", how);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AHelperWithAnUnknownSerialIsNeverReplugged(string? serial)
    {
        var helpers = new Helpers { UnknownSerial = true };
        int replugs = 0;
        try
        {
            using var rx = new RemoteReceiver(_ => helpers.Launch(new HelperSpec(serial, RadioFamily.SdrPlay, null)),
                () => [], new HelperSpec(serial, RadioFamily.SdrPlay, null), false, _ => replugs++);
            Assert.True(rx.WaitForFirstReport(5000));
            helpers.AskForNewOne(0);
            Assert.True(Wait(() => helpers.Started.Count == 2, 5), "the helper was not replaced");
            Assert.Equal(0, replugs);
        }
        finally
        {
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }

    [Fact]
    public void AHelperThatExitsAfterItsFirstReportIsNotMarkedReady()
    {
        var helpers = new Helpers();
        var helperDone = new ManualResetEventSlim();
        int launchCount = 0;
        (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            if (Interlocked.Increment(ref launchCount) == 1)
                return helpers.Launch(spec);

            var down = new AnonymousPipeServerStream(PipeDirection.Out);
            var up = new AnonymousPipeServerStream(PipeDirection.Out);
            var upEnd = new AnonymousPipeClientStream(PipeDirection.In, up.ClientSafePipeHandle);
            var t = new Thread(() =>
            {
                try
                {
                    using var writer = new StreamWriter(up, new UTF8Encoding(false)) { AutoFlush = true };
                    writer.WriteLine(JsonSerializer.Serialize(new WireMessage
                    {
                        Op = "status",
                        Status = new ReceiverStatus { IsRunning = false, RadioModel = "fake", RadioSerial = spec.Serial ?? "X" },
                    }, WireMessage.Json));
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
                finally { helperDone.Set(); }
            }) { IsBackground = true };
            t.Start();
            return (down, upEnd, () => t.Join(2000));
        }

        try
        {
            using var rx = new RemoteReceiver(Launch, () => [], new HelperSpec("X", RadioFamily.SdrPlay, null), false, _ => { });
            Assert.True(rx.WaitForFirstReport(5000));
            // Drop the first helper so the next Start() calls Connect() for the exiting second helper.
            helpers.Started[0].Up.Dispose();
            Assert.True(Wait(() => rx.HelperStateForTest == "None", 2));

            rx.AfterFirstReportForTest = () =>
            {
                Assert.True(helperDone.Wait(2000));
                Assert.True(Wait(() => rx.HelperStateForTest == "None", 2), "Read did not process EOF in time");
            };
            var ex = Assert.Throws<InvalidOperationException>(() => rx.Start());
            Assert.Contains("stopped before it was ready", ex.Message);
            Assert.Equal("None", rx.HelperStateForTest);
        }
        finally
        {
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }

    [Fact]
    public void ConnectReplaysSettingsAndModeBeforeAConcurrentStartSendsStart()
    {
        var ops = new List<string>();
        var firstSeen = new ManualResetEventSlim();
        var allowConnect = new ManualResetEventSlim();
        var helpers = new Helpers();
        int launchCount = 0;

        (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            if (Interlocked.Increment(ref launchCount) == 1)
                return helpers.Launch(spec);

            var down = new AnonymousPipeServerStream(PipeDirection.Out);
            var downEnd = new AnonymousPipeClientStream(PipeDirection.In, down.ClientSafePipeHandle);
            var up = new AnonymousPipeServerStream(PipeDirection.Out);
            var upEnd = new AnonymousPipeClientStream(PipeDirection.In, up.ClientSafePipeHandle);
            var thread = new Thread(() =>
            {
                try
                {
                    using var writer = new StreamWriter(up, new UTF8Encoding(false)) { AutoFlush = true };
                    writer.WriteLine(JsonSerializer.Serialize(new WireMessage
                    {
                        Op = "status",
                        Status = new ReceiverStatus { IsRunning = false, RadioModel = "fake", RadioSerial = spec.Serial ?? "R" },
                    }, WireMessage.Json));
                    using var reader = new StreamReader(downEnd, new UTF8Encoding(false));
                    while (reader.ReadLine() is { } raw)
                    {
                        var msg = JsonSerializer.Deserialize<WireMessage>(raw, WireMessage.Json);
                        if (msg is null) continue;
                        lock (ops) ops.Add(msg.Op == "set" ? $"set:{msg.Name}" : msg.Op ?? "");
                        if (msg.Op == "start")
                            writer.WriteLine(JsonSerializer.Serialize(new WireMessage
                            {
                                Id = msg.Id,
                                Op = "reply",
                                Status = new ReceiverStatus { IsRunning = true, RadioModel = "fake", RadioSerial = spec.Serial ?? "R" },
                            }, WireMessage.Json));
                    }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            }) { IsBackground = true };
            thread.Start();
            return (down, upEnd, () => thread.Join(2000));
        }

        try
        {
            using var rx = new RemoteReceiver(Launch, () => [], new HelperSpec("R", RadioFamily.SdrPlay, null), false, _ => { });
            Assert.True(rx.WaitForFirstReport(5000));
            rx.SetMode(Dsp.Mode.Nfm, 12500);
            rx.Volume = 0.42;

            rx.AfterFirstReportForTest = () =>
            {
                firstSeen.Set();
                Assert.True(allowConnect.Wait(5000));
            };

            // Trigger replacement after helper loss.
            helpers.AskForNewOne(0);
            Assert.True(firstSeen.Wait(5000), "Connect did not reach AfterFirstReportForTest");

            // A concurrent Start() arriving right after the first report must wait until replay completes.
            Exception? startError = null;
            var startThread = new Thread(() =>
            {
                try { rx.Start(); } catch (Exception e) { startError = e; }
            }) { IsBackground = true };
            startThread.Start();
            Thread.Sleep(100);
            allowConnect.Set();
            Assert.True(startThread.Join(5000));
            Assert.Null(startError);

            lock (ops)
            {
                int startIdx = ops.IndexOf("start");
                int volIdx = ops.IndexOf("set:Volume");
                int modeIdx = ops.IndexOf("setMode");
                Assert.True(startIdx >= 0, $"missing start in [{string.Join(", ", ops)}]");
                Assert.True(volIdx >= 0 && volIdx < startIdx, $"Volume not replayed before start: [{string.Join(", ", ops)}]");
                Assert.True(modeIdx >= 0 && modeIdx < startIdx, $"setMode not replayed before start: [{string.Join(", ", ops)}]");
            }
        }
        finally
        {
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }

    [Fact]
    public void RestartMarksNewHelperLostWhenStartTimesOut()
    {
        var helpers = new Helpers();
        int launches = 0;
        (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            int n = Interlocked.Increment(ref launches);
            if (n == 2) return WedgedHelper(spec.Serial ?? "T", keepReporting: true, running: false);
            return helpers.Launch(spec);
        }
        try
        {
            using var rx = new RemoteReceiver(Launch, () => [], new HelperSpec("T", RadioFamily.SdrPlay, null), false, _ => { });
            rx.StartTimeoutMs = 300;
            string? told = null;
            rx.Failed += why => told = why;
            Assert.True(rx.WaitForFirstReport(5000));
            rx.Start();
            Assert.True(Wait(() => helpers.Started.Count == 1 && helpers.Started[0].Real.IsRunning, 2));

            helpers.AskForNewOne(0);
            Assert.True(Wait(() => told is not null, 5), "Restart timeout did not report failure");
            Assert.Equal("None", rx.HelperStateForTest);

            // Next Start() must replace the wedged helper rather than reusing it.
            rx.Start();
            Assert.True(Wait(() => launches == 3 && helpers.Started.Count == 2 && helpers.Started[1].Real.IsRunning, 5),
                "wedged replacement helper was not replaced on next Start");
            Assert.True(rx.IsRunning);
        }
        finally
        {
            foreach (var h in helpers.Started) h.Up.Dispose();
        }
    }
}
