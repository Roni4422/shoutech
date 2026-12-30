using Microsoft.Extensions.DependencyInjection;
using ShouTech.App.Views;
using ShouTech.App.Configuration;
using ShouTech.Application.Services;
using ShouTech.Domain.Interfaces;
using ShouTech.Infrastructure;
using ShouTech.Domain;

namespace ShouTech.App.Services
{
    /// <summary>
    /// Microsoft DI registrations for process-wide and company-scoped services.
    /// The AppHost compatibility facade remains the public bootstrap entry point
    /// while UI consumers migrate to constructor injection.
    /// </summary>
    public static partial class AppHost
    {
        public static void ConfigureDesktopServices(IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            // Register the company registry implementation once so both
            // contracts resolve to the same object and share local/database state.
            services.AddSingleton<CoRegSvc>();
            services.AddSingleton<ICompanyRegistryService>(sp => sp.GetRequiredService<CoRegSvc>());
            services.AddSingleton<ICoRegSvc>(sp => sp.GetRequiredService<CoRegSvc>());

            // These process-wide services are also used by legacy static
            // consumers. Register the existing compatibility instances rather
            // than constructing parallel copies inside the container.
            services.AddSingleton<IAuthSvc>(Auth);
            services.AddSingleton<IDataServ>(Data);
            services.AddSingleton<IDataService>(sp => sp.GetRequiredService<IDataServ>());
            services.AddSingleton<ICoCreateSvc>(CompanyCreation);
            services.AddSingleton<IPermServ>(Permissions);
            services.AddSingleton<ISessionManager>(Session);

            // Logging and the offline-first application services are singletons.
            // Factories defer dependent construction until AppHost.Initialize,
            // after configuration has been loaded and the logger is ready.
            services.AddSingleton<ILogServ>(Logging);
            services.AddSingleton<INavServ>(sp => new NavServ(sp.GetRequiredService<ILogServ>()));
            services.AddSingleton<IConnSvc>(sp => new ConnServ(sp.GetRequiredService<ILogServ>()));
            services.AddSingleton<IDevInfoSv>(sp => new DevInfoSv(sp.GetRequiredService<ILogServ>()));
            services.AddSingleton<ILicenSvc>(sp => new LicenSvc(
                sp.GetRequiredService<ILogServ>(),
                sp.GetRequiredService<IDevInfoSv>()));
            services.AddSingleton<EntitlementService>(sp => EntitlementService.CreateDefault(
                sp.GetRequiredService<ILogServ>(),
                sp.GetRequiredService<IDevInfoSv>()));
            services.AddSingleton<ISyncSvc>(sp => new SyncServ(
                sp.GetRequiredService<ILogServ>(),
                sp.GetRequiredService<IDevInfoSv>()));
            services.AddSingleton<IBkpServ>(sp => new BkpServ(
                sp.GetRequiredService<ILogServ>(),
                sp.GetRequiredService<IDevInfoSv>(),
                sp.GetRequiredService<ISyncSvc>(),
                sp.GetRequiredService<IPermServ>()));
            services.AddSingleton<IOnlCoord>(sp => new OnlCoord(
                sp.GetRequiredService<IConnSvc>(),
                sp.GetRequiredService<ILicenSvc>(),
                sp.GetRequiredService<IBkpServ>(),
                sp.GetRequiredService<ISyncSvc>(),
                sp.GetRequiredService<IDevInfoSv>(),
                sp.GetRequiredService<ILogServ>()));
            services.AddSingleton<IAuditService>(sp => new AuditService(sp.GetRequiredService<ILogServ>()));

            ConfigureCompanyServices(services);

            // WPF windows are created per navigation/startup request.
            services.AddTransient<Lang>();
            services.AddTransient<SplWin>();
            services.AddTransient<ComWin>();
            services.AddTransient<LogWin>();
            services.AddTransient<MWin>();
        }


        /// <summary>
        /// Registers all database-bound services as company-scoped services.
        /// Each scope captures one immutable provider/connection pair; a
        /// company switch replaces and disposes the complete scope.
        /// </summary>
        private static void ConfigureCompanyServices(IServiceCollection services)
        {
            services.AddScoped(_ => new CompanyDbCtx(
                ResolveDatabaseProvider(),
                ResolveDatabaseConnection() ?? string.Empty));

            services.AddScoped<JournalRepository>(sp => {
                var db = GetCompanyDb(sp);
                return new JournalRepository(db.Provider, db.Connection);
            });
            services.AddScoped<JournalService>(sp => new JournalService(sp.GetRequiredService<JournalRepository>()));

            services.AddScoped<BudgetService>(sp => {
                var db = GetCompanyDb(sp);
                return new BudgetService(new BudgetRepository(db.Provider, db.Connection), Permissions.Has);
            });
            services.AddScoped<QualityService>(sp => {
                var db = GetCompanyDb(sp);
                return new QualityService(new QualityRepository(db.Provider, db.Connection));
            });
            services.AddScoped<CrmService>(sp => {
                var db = GetCompanyDb(sp);
                return new CrmService(new CrmRepository(db.Provider, db.Connection));
            });
            services.AddScoped<WarrantyService>(sp => {
                var db = GetCompanyDb(sp);
                return new WarrantyService(db.Provider, db.Connection);
            });
            services.AddScoped<CommService>(sp => {
                var db = GetCompanyDb(sp);
                return new CommService(new CommRepository(db.Provider, db.Connection), sp.GetRequiredService<JournalRepository>());
            });
            services.AddScoped<ContractService>(sp => {
                var db = GetCompanyDb(sp);
                return new ContractService(new ContractRepository(db.Provider, db.Connection));
            });
            services.AddScoped<RecurService>(sp => {
                var db = GetCompanyDb(sp);
                return new RecurService(new RecurRepository(db.Provider, db.Connection),
                    new CommercialDocumentRepository(db.Provider, db.Connection),
                    new OrderDocumentRepository(db.Provider, db.Connection));
            });
            services.AddScoped<HrService>(sp => {
                var db = GetCompanyDb(sp);
                return new HrService(new HrRepository(db.Provider, db.Connection));
            });
            services.AddScoped<PosService>(sp => {
                var db = GetCompanyDb(sp);
                return new PosService(new PosRepository(db.Provider, db.Connection));
            });
            services.AddScoped<ProjectService>(sp => {
                var db = GetCompanyDb(sp);
                return new ProjectService(new ProjectRepository(db.Provider, db.Connection));
            });
            services.AddScoped<AssetService>(sp => {
                var db = GetCompanyDb(sp);
                return new AssetService(new AssetRepository(db.Provider, db.Connection));
            });
            services.AddScoped<ReconciliationService>(sp => {
                var db = GetCompanyDb(sp);
                return new ReconciliationService(new ReconciliationRepository(db.Provider, db.Connection));
            });
            services.AddScoped<MasterCardService>(sp => {
                var db = GetCompanyDb(sp);
                return new MasterCardService(new MasterCardRepository(db.Provider, db.Connection));
            });
            services.AddScoped<ChequeService>(sp => {
                var db = GetCompanyDb(sp);
                return new ChequeService(new ChequeRepository(db.Provider, db.Connection), sp.GetRequiredService<JournalRepository>());
            });
            services.AddScoped<MfgOrderService>(sp => {
                var db = GetCompanyDb(sp);
                return new MfgOrderService(new MfgOrderRepository(db.Provider, db.Connection));
            });
            services.AddScoped<BomService>(sp => {
                var db = GetCompanyDb(sp);
                return new BomService(new BomRepository(db.Provider, db.Connection));
            });
            services.AddScoped<MfgOpsService>(sp => {
                var db = GetCompanyDb(sp);
                return new MfgOpsService(new MfgOpsRepository(db.Provider, db.Connection));
            });
            services.AddScoped<PlanningService>(sp => {
                var db = GetCompanyDb(sp);
                return new PlanningService(new PlanningRepository(db.Provider, db.Connection));
            });
            services.AddScoped<OrderService>(sp => {
                var db = GetCompanyDb(sp);
                var orders = new OrderService(
                    new OrderDocumentRepository(db.Provider, db.Connection),
                    new CommercialDocumentRepository(db.Provider, db.Connection));
                orders.CommissionHook = async (companyKey, docId, userId, cancellationToken) => {
                    try {
                        await sp.GetRequiredService<CommService>()
                            .GenerateForInvoiceAsync(companyKey, docId, userId, cancellationToken);
                    }
                    catch (Exception ex) {
                        Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AppHost.CommissionHook");
                    }
                };
                return orders;
            });
            services.AddScoped<PurchaseRequisitionWorkflowService>(sp => {
                var db = GetCompanyDb(sp);
                return new PurchaseRequisitionWorkflowService(
                    new PurchaseRequisitionWorkflowRepository(db.Provider, db.Connection),
                    sp.GetRequiredService<OrderService>(), Permissions.Has);
            });
            services.AddScoped<DefinitionService>(sp => {
                var db = GetCompanyDb(sp);
                return new DefinitionService(new DefinitionRepository(db.Provider, db.Connection));
            });
            services.AddScoped<OperationsService>(sp => {
                var db = GetCompanyDb(sp);
                var repo = new OperationsRepository(db.Provider, db.Connection);
                return new OperationsService(repo,
                    async (company, from, reason, user, ct) => {
                        var result = await new StockRecalculationService(db.Provider, db.Connection)
                            .RecalculateAsync(company, null, null, from, reason, user, ct);
                        return new ShouTech.Domain.Entities.RecalculationOutcome(
                            result.JobId, result.MovementsReplayed, result.ValueDelta);
                    },
                    (company, from, to, ct) => new StockRecalculationService(db.Provider, db.Connection)
                        .PreviewAsync(company, null, null, from, to, ct),
                    (company, from, to, reason, user, entryDate, preview, ct) =>
                        new StockRecalculationService(db.Provider, db.Connection)
                            .ApplyAsync(company, null, null, from, to, reason, user, entryDate, preview, ct),
                    (company, ct) => new StockRecalculationService(db.Provider, db.Connection)
                        .GetOpenPeriodRangeAsync(company, ct));
            });
            services.AddScoped<PurchaseDocumentAttachmentService>(sp => {
                var db = GetCompanyDb(sp);
                return new PurchaseDocumentAttachmentService(
                    new PurchaseDocumentAttachmentRepository(db.Provider, db.Connection),
                    sp.GetRequiredService<OrderService>(), Permissions.Has,
                    (user, action, details) => Audit.LogUserActionAsync(user, action, details));
            });
            services.AddScoped<PurchaseMatchService>(sp => {
                var db = GetCompanyDb(sp);
                return new PurchaseMatchService(
                    new PurchaseMatchPolicyRepository(db.Provider, db.Connection), Permissions.Has,
                    (user, action, details) => Audit.LogUserActionAsync(user, action, details));
            });
            services.AddScoped<PurchaseLandedCostService>(sp => {
                var db = GetCompanyDb(sp);
                return new PurchaseLandedCostService(
                    new PurchaseLandedCostRepository(db.Provider, db.Connection), Permissions.Has);
            });
            services.AddScoped<AccountingStructureRepository>(sp => {
                var db = GetCompanyDb(sp);
                return new AccountingStructureRepository(db.Provider, db.Connection);
            });
            services.AddScoped<DatabaseHealth>(sp => {
                var db = GetCompanyDb(sp);
                return new DatabaseHealth(db.Provider, db.Connection);
            });
            services.AddScoped<IDatabaseHealth>(sp => sp.GetRequiredService<DatabaseHealth>());

            // Company-bound windows are created per navigation inside the active scope.
            services.AddTransient<BudgetWin>();
            services.AddTransient<MaintenanceWin>();
            services.AddTransient<JrnWin>();
            services.AddTransient<InstallmentsWin>();
            services.AddKeyedTransient<CshWin>(CshKind.Receipt, (sp, key) =>
                new CshWin((CshKind)key!, sp.GetRequiredService<JournalService>(),
                    sp.GetRequiredService<JournalRepository>()));
            services.AddKeyedTransient<CshWin>(CshKind.Payment, (sp, key) =>
                new CshWin((CshKind)key!, sp.GetRequiredService<JournalService>(),
                    sp.GetRequiredService<JournalRepository>()));
        }

        private static CompanyDbCtx GetCompanyDb(IServiceProvider services)
        {
            var db = services.GetRequiredService<CompanyDbCtx>();
            if (string.IsNullOrWhiteSpace(db.Connection))
                throw new InvalidOperationException("The active company database connection is not configured.");
            return db;
        }

    }
}
