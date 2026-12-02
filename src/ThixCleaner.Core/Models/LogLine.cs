namespace ThixCleaner.Core.Models;

/// <summary>One line of a protocol or of a program's output (the log of a run, the output of winget or brew): its time, its text, whether it is an error.</summary>
public sealed record LogLine(DateTimeOffset? Time, string Text, bool IsError);
