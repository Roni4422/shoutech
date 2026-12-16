using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.App.Views;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Manufacturing + HR/Payroll menu audit guards (2026-12-16): every
/// ribbon button on the two tabs routes to a real window, every
/// window carries a bottom Close (report family through RptBase),
/// search Enter jumps to the next matching schedule row, the
/// manufacturing repost entry opens on manufacturing orders, and
/// department / reports-to cycles are refused by the service.
/// </summary>
public sealed class MfgHrMenuT
{
    private static readonly string[] ManufacturingKeys =
    {
        "Manufacturing.ManufacturingModels", "Manufacturing.ManufacturingProcess",
        "Manufacturing.Planning", "Manufacturing.ManufacturingFeasibility",
        "Manufacturing.SearchManufacturing", "Manufacturing.WorkCenters",
        "Manufacturing.JobCards", "Manufacturing.ManufacturingCostVariance",
        "Manufacturing.RawMaterialCostVariance", "Manufacturing.AdditionalCostVariance",
        "Manufacturing.ManufacturedMaterialCostVariance",
        "Manufacturing.ManufacturedMaterialCosts", "Manufacturing.RepostManufacturing",
        "Manufacturing.OperationsReport"
    };

    private static readonly string[] HrKeys =
    {
        "HR.Employees", "HR.Departments", "HR.Designations", "HR.Attendance",
        "HR.Leave", "HR.Structures", "HR.Payroll", "HR.Loans",
        "HR.FinalSettlement", "HR.PayrollSummary", "HR.PayslipReport",
        "HR.AttendanceSummary", "HR.LeaveBalances"
    };

    [Fact]
    public void EveryManufacturingAndHrButtonRoutes()
    {
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "app", "Views", "MWin.xaml"));
        var routers = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "RibbonNav.cs"))
            + File.ReadAllText(Path.Combine(root, "app", "SvcApp", "RptNav.cs"));
        foreach (var key in ManufacturingKeys.Concat(HrKeys))
        {
            Assert.Contains($"\"{key}\"", xaml);
            Assert.Contains($"case \"{key}\"", routers);
        }
    }

    [Fact]
    public void EveryWindowHasBottomClose()
    {
        var root = FindRepoRoot();
        // Report family: Close lives in RptBase's bottom bar.
        var rptBase = File.ReadAllText(Path.Combine(root, "app", "Views", "RptBase.cs"));
        Assert.Contains("\"Common.Close\"", rptBase);
        Assert.Contains("_close.Click += (_, _) => Close();", rptBase);
        Assert.Contains("_search.Click += (_, _) => OpenGridSearch();", rptBase);

        foreach (var file in new[]
        {
            "BomWin.cs", "MfgWin.cs", "MfgPlanWin.cs", "MfgListWin.cs",
            "MfgOpsWin.cs", "RepostWin.cs", "HrEmW.cs", "HrOrgWins.cs",
            "HrAtW.cs", "HrLeaveWin.cs", "HrStW.cs", "HrPayrollWin.cs",
            "HrLoanWin.cs", "HrEosWin.cs"
        })
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.True(text.Contains("\"Common.Close\""),
                $"{file} has no Close button");
            Assert.True(text.Contains("Dock.Bottom") || text.Contains("BottomBar"),
                $"{file} has no bottom action bar");
        }
    }

    [Fact]
    public void ManufacturingRepostOpensOnManufacturing()
    {
        var root = FindRepoRoot();
        var nav = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "RibbonNav.cs"));
        Assert.Contains("new RepostWin(\"mfg\")", nav);
    }

    [Theory]
    [InlineData(5, -1, 2, 2)]   // first match from no selection
    [InlineData(5, 2, 2, 2)]    // wraps back to the only match
    [InlineData(5, 4, 0, 0)]    // wraps past the end
    [InlineData(0, -1, 0, -1)]  // empty schedule
    public void SearchJumpFindsNextMatchWrapping(int count, int current, int matchAt, int expected)
    {
        var index = F2Ui.FindNextIndex(count, current, i => i == matchAt);
        Assert.Equal(expected, index);
    }

    [Fact]
    public void SearchJumpNoMatchKeepsSelection()
        => Assert.Equal(-1, F2Ui.FindNextIndex(3, 1, _ => false));

    [Fact]
    public async Task DepartmentAndReportsToCyclesRefused()
    {
        var root = Path.Combine(Path.GetTempPath(), "mfg-hr-menu-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "hr.db");
        try
        {
            Assert.True((await SchemaMigrator.ApplyAllAsync("SQLite", dbPath)).Success);
            var connectionString = $"Data Source={dbPath};";
            var companyId = Guid.NewGuid();
            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText =
                    $"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) " +
                    $"VALUES ('{companyId:D}', 'MHR1', 'Menu Test', 'Menu Test', 'SAR');";
                cmd.ExecuteNonQuery();
            }
            var service = new HrService(new HrRepository("SQLite", connectionString));

            var parent = new HrDepartment { Code = "P", NameEn = "Parent" };
            await service.SaveDepartmentAsync("MHR1", parent, "tester");
            var child = new HrDepartment { Code = "C", NameEn = "Child", ParentId = parent.Id };
            await service.SaveDepartmentAsync("MHR1", child, "tester");
            parent.ParentId = child.Id;
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.SaveDepartmentAsync("MHR1", parent, "tester"));

            HrEmployee Employee(string code, Guid? reportsTo) => new()
            {
                EmployeeCode = code, FirstName = code, HireDate = "2026-01-01",
                Status = HrEmployeeStatuses.Active, EmploymentType = HrEmploymentTypes.FullTime,
                SalaryMode = HrSalaryModes.Bank, ReportsToId = reportsTo
            };
            var boss = Employee("E1", null);
            await service.SaveEmployeeAsync("MHR1", boss, "tester");
            var worker = Employee("E2", boss.Id);
            await service.SaveEmployeeAsync("MHR1", worker, "tester");
            boss.ReportsToId = worker.Id;
            await Assert.ThrowsAnyAsync<Exception>(
                () => service.SaveEmployeeAsync("MHR1", boss, "tester"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
