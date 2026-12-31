using System;
using System.IO;
using Xunit;

namespace Kern.Tests
{
    /// <summary>Cross-cutting audit guards (2026-12-31): no dead
    /// shell commands, no placeholder workspace fallback for an
    /// unrouted ribbon key, no hardcoded company/currency in the
    /// label-designer preview, and no silent catch.</summary>
    public class AudDeadT
    {
        private static string Read(string relative)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null &&
                   !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                dir = dir.Parent;
            var root = dir?.FullName ??
                throw new InvalidOperationException("repo root not found");
            return File.ReadAllText(Path.Combine(
                root, relative.Replace('/', Path.DirectorySeparatorChar)));
        }

        [Fact]
        public void ShellHasNoDeadCommandsOrPlaceholderFallback()
        {
            var vm = Read("app/VwMdl/MainShVM.cs");
            foreach (var dead in new[]
                     {
                         "SaveCommand", "UndoCommand", "RedoCommand",
                         "PrintCommand", "FindCommand", "SettingsCommand",
                         "ReportsCommand", "ImportCommand", "ExportCommand",
                         "NavigateToModule"
                     })
                Assert.DoesNotContain(dead, vm);
            // An unrouted ribbon key is a numbered failure, never a
            // placeholder workspace pretending to be the window.
            Assert.Contains("ErrorCodes.NavigationFailed", vm);
        }

        [Fact]
        public void LabelPreviewUsesLiveCompanyAndCurrency()
        {
            var surface = Read("app/Views/LabelDesignSurface.cs");
            Assert.Contains("AppState.CurrentCompanyDisplayName", surface);
            Assert.Contains("CoCcy.Code()", surface);
            Assert.DoesNotContain("\"CURRENCY\" => \"KWD\"", surface);
            Assert.DoesNotContain("\"COMPANY_NAME\" => \"Company\"", surface);
        }

        [Fact]
        public void ErrorIndexCleanupIsNotSilent()
        {
            var data = Read("app/SvcApp/Data.cs");
            Assert.DoesNotContain("catch (IOException) { }", data);
        }
    }
}
