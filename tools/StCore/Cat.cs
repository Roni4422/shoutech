using System.Diagnostics;

namespace ShouTech.Tools;

/// <summary>Where a root tool may run (stage 16 classification).</summary>
public enum ToolClass
{
    /// <summary>Main window and standalone, even when main is broken.</summary>
    Everywhere,

    /// <summary>
    /// Main window only: needs an open company, user, session and
    /// permissions. Run from outside it must open the main program
    /// or refuse with a clear message, never work without context.
    /// </summary>
    MainOnly,
}

public sealed record ToolInfo(
    string Id,
    string ExeName,
    ToolClass Class,
    string FunctionEn);

/// <summary>
/// The classified root-tools catalog (stage 16.1). Every entry has a
/// real function; there is no tool without one. Hotkey is deliberately
/// absent: shortcuts live inside the main window and no standalone
/// session need is proven.
/// </summary>
public static class ToolCat
{
    public const string MainExe = "ShouTech.ERP.exe";

    public static IReadOnlyList<ToolInfo> All { get; } = new[]
    {
        new ToolInfo("supp", "StSupp.exe", ToolClass.Everywhere,
            "Contact the company: chat with images, local outbox, ticket follow-up."),
        new ToolInfo("fix", "StFix.exe", ToolClass.Everywhere,
            "Repair company databases: backup, integrity, missing migrations, indexes, report."),
        new ToolInfo("srv", "StSrv.exe", ToolClass.Everywhere,
            "Server and installation information and diagnostics."),
        new ToolInfo("upd", "StUpd.exe", ToolClass.Everywhere,
            "Safe signed update and program repair with rollback."),
        new ToolInfo("act", "StAct.exe", ToolClass.Everywhere,
            "Re-activate the program by email/password or signed activation file; demo mode."),
        new ToolInfo("backup", "", ToolClass.MainOnly,
            "Company backup: needs the open company and its permissions."),
        new ToolInfo("restore", "", ToolClass.MainOnly,
            "Company restore: needs the open company and its permissions."),
        new ToolInfo("migrate", "", ToolClass.MainOnly,
            "Data migration into a company: needs company context and audit."),
        new ToolInfo("branch", "", ToolClass.MainOnly,
            "Branch sync service tied to a signed-in session."),
        new ToolInfo("activate-in-company", "", ToolClass.MainOnly,
            "Activation inside an open company (module licensing context)."),
    };

    public static ToolInfo? Find(string id) =>
        All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Decision for running a tool from outside the main window.
    /// Everywhere tools run; MainOnly tools open the main program
    /// when it exists beside them, otherwise refuse clearly.
    /// </summary>
    public static (bool Run, bool OpenMain, string Reason) OutsideDecision(
        ToolInfo tool, string installDir)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (tool.Class == ToolClass.Everywhere)
            return (true, false, "");
        var main = Path.Combine(installDir, MainExe);
        return File.Exists(main)
            ? (false, true, "This tool needs an open company and a signed-in user; opening ShouTech ERP.")
            : (false, false, "This tool needs an open company and a signed-in user. Open ShouTech ERP and run it from the main window.");
    }

    /// <summary>
    /// A tool whose version does not match the main program beside it
    /// refuses with a clear message (stage 16.2). Matching means the
    /// same major.minor; patch may differ during a staged update.
    /// No main program beside the tool is not a mismatch: repair and
    /// contact must work when the main program is broken or missing.
    /// </summary>
    public static (bool Ok, string Reason) VersionCompat(string installDir, Version toolVersion)
    {
        ArgumentNullException.ThrowIfNull(toolVersion);
        var main = Path.Combine(installDir, MainExe);
        if (!File.Exists(main))
            return (true, "");
        string? raw;
        try
        {
            raw = FileVersionInfo.GetVersionInfo(main).FileVersion;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (true, "");
        }
        if (!Version.TryParse(raw, out var mainVersion))
            return (true, "");
        return mainVersion.Major == toolVersion.Major && mainVersion.Minor == toolVersion.Minor
            ? (true, "")
            : (false,
               $"This tool is version {toolVersion.Major}.{toolVersion.Minor} but ShouTech ERP beside it is " +
               $"{mainVersion.Major}.{mainVersion.Minor}. Reinstall or update ShouTech so the tools match the program.");
    }

    public static Version OwnVersion =>
        typeof(ToolCat).Assembly.GetName().Version ?? new Version(10, 6, 0);
}
