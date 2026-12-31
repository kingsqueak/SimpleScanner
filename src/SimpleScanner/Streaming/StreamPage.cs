// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Reflection;

namespace SimpleScanner.Streaming;

/// <summary>
/// The stream server's embedded web interface (Streaming/Web/* and Assets/icon.png), loaded once from the assembly.
/// </summary>
internal static class StreamPage
{
    public static string Html { get; } = ReadText("SimpleScanner.Web.index.html");
    public static string Css { get; } = ReadText("SimpleScanner.Web.app.css");
    public static string Js { get; } = ReadText("SimpleScanner.Web.app.js");
    public static string Manifest { get; } = ReadText("SimpleScanner.Web.manifest.json");
    public static byte[] Icon { get; } = ReadBytes("SimpleScanner.icon.png");

    private static string ReadText(string name)
    {
        using var stream = Open(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static byte[] ReadBytes(string name)
    {
        using var stream = Open(name);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static Stream Open(string name) =>
        typeof(StreamPage).GetTypeInfo().Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidOperationException($"Missing embedded web resource: {name}");
}
