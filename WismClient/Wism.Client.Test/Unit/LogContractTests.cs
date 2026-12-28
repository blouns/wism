using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;
using Wism.Client.Common;

namespace Wism.Client.Test.Unit;

[TestFixture, NonParallelizable]
public sealed class LogContractTests
{
    private LogTraceScope scope;
    private RecordingLogListener sink;

    [SetUp]
    public void SetUp()
    {
        scope = new LogTraceScope();
        sink = new RecordingLogListener();
        Trace.Listeners.Add(sink);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            if (sink != null)
                sink.ThrowOnWrite = sink.ThrowOnFlush = false;
            scope?.Dispose();
        }
        finally
        {
            sink?.Dispose();
        }
    }

    [TestCase("{\"phase\":\"ready\",\"n\":2}")]
    [TestCase("unfinished { value")]
    [TestCase("unmatched } value")]
    [TestCase("{{already rendered}}")]
    public void NoArgumentsAreLiteralAtBothEntryPoints(string message)
    {
        Log.WriteLine(Log.TraceLevel.Information, message);
        Log.WriteLineIf(Log.TraceLevel.Information, message);
        Assert.That(sink.Lines.Count, Is.EqualTo(2));
        foreach (var line in sink.Lines) Assert.That(line, Does.EndWith(", Information, \"" + message + "\""));
    }

    [Test]
    public void WriteLineForwardsArgumentsAndEscapedTemplateBraces()
    {
        Log.WriteLine(Log.TraceLevel.Warning, "{{item}} {0}: {1:D3}", "Ada", 7);
        Assert.That(sink.Lines.Single(), Does.EndWith(", Warning, \"{item} Ada: 007\""));
    }

    [Test]
    public void FormattedArgumentIsRenderedOnceAndItsBracesAreNotReparsed()
    {
        var value = new CountingValue();
        Log.WriteLine(Log.TraceLevel.Information, "value={0}", value);
        Assert.That(value.Calls, Is.EqualTo(1));
        Assert.That(sink.Lines.Single(), Does.EndWith("\"value={literal}\""));
        Log.WriteLineIf(Log.TraceLevel.Information, "value={0}", value);
        Assert.That(value.Calls, Is.EqualTo(2));
    }

    [Test]
    public void CompositeFormattingKeepsCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Log.WriteLineIf(Log.TraceLevel.Information, "value={0:F1}", 1.5m);
            Assert.That(sink.Lines.Single(), Does.EndWith("\"value=1,5\""));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Test]
    public void ExplicitNullAndEmptyArgumentArraysAreLiteral()
    {
        Log.WriteLine(Log.TraceLevel.Information, "{value}", (object[])null);
        Log.WriteLineIf(Log.TraceLevel.Information, "{value}", Array.Empty<object>());
        Assert.That(sink.Lines.Count, Is.EqualTo(2));
        foreach (var line in sink.Lines) Assert.That(line, Does.EndWith("\"{value}\""));
    }

    [Test]
    public void NullMessageIsRejectedWithoutWriting()
    {
        Assert.Throws<ArgumentNullException>(() => Log.WriteLine(Log.TraceLevel.Error, null));
        Assert.Throws<ArgumentNullException>(() => Log.WriteLineIf(Log.TraceLevel.Error, null));
        Assert.That(sink.Lines, Is.Empty);
    }

    [Test]
    public void InvalidNonemptyCompositeFormatStillFailsWithoutWriting()
    {
        Assert.Throws<FormatException>(() => Log.WriteLine(Log.TraceLevel.Error, "missing {1}", 7));
        Assert.Throws<FormatException>(() => Log.WriteLineIf(Log.TraceLevel.Error, "missing {1}", 7));
        Assert.That(sink.Lines, Is.Empty);
    }

    [TestCase(Log.TraceLevel.Warning)]
    [TestCase(Log.TraceLevel.Error)]
    [TestCase(Log.TraceLevel.Critical)]
    public void WarningAndAboveDrainEarlierInformationSynchronously(Log.TraceLevel level)
    {
        Log.WriteLine(Log.TraceLevel.Information, "prior");
        var before = sink.Flushes;
        var thread = Environment.CurrentManagedThreadId;
        Log.WriteLine(level, "fixed message");
        Assert.That(sink.Lines.Count, Is.EqualTo(2));
        Assert.That(sink.Lines.Last(), Does.EndWith(", " + level + ", \"fixed message\""));
        Assert.That(sink.WriteThread, Is.EqualTo(thread));
        Assert.That(sink.FlushThread, Is.EqualTo(thread));
        Assert.That(sink.Flushes, Is.EqualTo(before + 1));
        Assert.That(Trace.AutoFlush, Is.False);
    }

    [Test]
    public void DisabledInformationSkipsFormattingAndConsoleButKeepsWarnings()
    {
        Log.MinimumLevel = Log.TraceLevel.Warning;
        var value = new CountingValue();
        var original = Console.Out;
        using var console = new StringWriter();
        try
        {
            Console.SetOut(console);
            Log.WriteLine(Log.TraceLevel.Information, "ignored {0}", value);
            Log.WriteLineIf(Log.TraceLevel.Information, "invalid {4}", 1);
            new WismLogger().LogInformation("ignored");
            new WismLogger().LogWarning("kept");
        }
        finally { Console.SetOut(original); }
        Assert.That(value.Calls, Is.Zero);
        Assert.That(console.ToString(), Is.EqualTo("[Warning] kept" + Environment.NewLine));
        Assert.That(sink.Lines.Single(), Does.EndWith(", Warning, \"kept\""));
    }

    [Test]
    public void HostCanOwnConsoleEchoWithoutDuplicatingItsMessages()
    {
        var original = Console.Out;
        using var console = new StringWriter();
        try
        {
            Console.SetOut(console);
            new WismLogger().LogInformation("harness");
            var host = new WismLogger { EchoToConsole = false };
            host.LogInformation("info");
            host.LogWarning("warning");
            host.LogError("error");
        }
        finally { Console.SetOut(original); }
        Assert.That(console.ToString(), Is.EqualTo("[Information] harness" + Environment.NewLine));
        Assert.That(sink.Lines.Count, Is.EqualTo(4));
    }

    [Test]
    public void WismLoggerErrorPreservesExceptionTextAndConsoleOutput()
    {
        var message = new InvalidOperationException("Bad payload {\"id\":1}").ToString();
        var original = Console.Out;
        using var console = new StringWriter();
        try
        {
            Console.SetOut(console);
            new WismLogger().LogError(message);
        }
        finally { Console.SetOut(original); }
        Assert.That(sink.Lines.Single(), Does.EndWith(", Error, \"" + message + "\""));
        Assert.That(console.ToString(), Does.Contain("[Error] " + message));
        Assert.That(sink.Flushes, Is.EqualTo(1));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(4096)]
    public void EmptyAndLargeBurstsPreserveOrderAndDrainOnExplicitFlush(int count)
    {
        for (var i = 0; i < count; i++) Log.WriteLine(Log.TraceLevel.Information, "row-" + i.ToString("D4"));
        Assert.That(sink.Lines.Count, Is.EqualTo(count));
        Log.Flush();
        var drained = sink.Flushes;
        Log.Flush();
        Assert.That(sink.Flushes, Is.EqualTo(drained));
        if (count == 0) Assert.That(drained, Is.Zero);
        else Assert.That(drained, Is.InRange(1, Math.Max(1, count - 1)));
        for (var i = 0; i < count; i++)
            Assert.That(sink.Lines[i], Does.EndWith("\"row-" + i.ToString("D4") + "\""));
    }

    [Test]
    public void ExplicitFlushAndHostCloseDrainBufferedWriter()
    {
        using var bytes = new MemoryStream();
        var writer = new StreamWriter(bytes, new UTF8Encoding(false), 1024, leaveOpen: true);
        var buffered = new TextWriterTraceListener(writer);
        Trace.Listeners.Add(buffered);
        Log.WriteLine(Log.TraceLevel.Information, "before-flush");
        Assert.That(bytes.Length, Is.Zero);
        Log.Flush();
        Assert.That(Encoding.UTF8.GetString(bytes.ToArray()), Does.Contain("before-flush"));
        Log.WriteLine(Log.TraceLevel.Information, "before-close");
        Trace.Close(); // Only test-owned listeners are attached inside this fixture.
        var text = Encoding.UTF8.GetString(bytes.ToArray());
        Assert.That(text, Does.Contain("before-close"));
        Assert.That(text.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries).Length, Is.EqualTo(2));
        Assert.That(sink.Closes, Is.EqualTo(1));
    }

    [Test]
    public void ListenerWriteFailuresAreNotSwallowed()
    {
        sink.ThrowOnWrite = true;
        Assert.Throws<IOException>(() => Log.WriteLine(Log.TraceLevel.Error, "write failure"));
        Assert.That(sink.Lines, Is.Empty);
    }

    [Test]
    public void ListenerFlushFailuresAreNotSwallowed()
    {
        sink.ThrowOnFlush = true;
        Assert.Throws<IOException>(() => Log.WriteLine(Log.TraceLevel.Critical, "flush failure"));
        Assert.That(sink.Lines.Count, Is.EqualTo(1));
    }

    private sealed class CountingValue
    {
        public int Calls;
        public override string ToString() { Calls++; return "{literal}"; }
    }
}

// Process-global Trace mutation requires a dedicated sequential fixture/process.
// Existing listeners are detached, NEVER closed, then restored in original order.
internal sealed class LogTraceScope : IDisposable
{
    private readonly TraceListener[] saved;
    private readonly bool autoFlush;
    private readonly Log.TraceLevel minimum;
    public LogTraceScope()
    {
        RuntimeHelpers.RunClassConstructor(typeof(Log).TypeHandle);
        Log.Flush();
        minimum = Log.MinimumLevel;
        Log.MinimumLevel = Log.TraceLevel.Information;
        saved = Trace.Listeners.Cast<TraceListener>().ToArray();
        autoFlush = Trace.AutoFlush;
        Trace.Listeners.Clear();
        Trace.AutoFlush = false;
    }
    public void Dispose()
    {
        try
        {
            Log.Flush();
            foreach (TraceListener listener in Trace.Listeners) listener.Close();
        }
        finally
        {
            Trace.Listeners.Clear();
            Trace.Listeners.AddRange(saved);
            Trace.AutoFlush = autoFlush;
            Log.MinimumLevel = minimum;
        }
    }
}

internal sealed class RecordingLogListener : TraceListener
{
    public readonly List<string> Lines = new List<string>();
    public int Flushes, Closes, WriteThread, FlushThread;
    public bool ThrowOnWrite, ThrowOnFlush;
    public override void Write(string message) => WriteLine(message);
    public override void WriteLine(string message)
    {
        if (ThrowOnWrite) throw new IOException("Injected write failure");
        WriteThread = Environment.CurrentManagedThreadId;
        Lines.Add(message);
    }
    public override void Flush()
    {
        if (ThrowOnFlush) throw new IOException("Injected flush failure");
        FlushThread = Environment.CurrentManagedThreadId;
        Flushes++;
    }
    public override void Close() { Closes++; }
}
