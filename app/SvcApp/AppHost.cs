using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using ShouTech.App.Views;
using ShouTech.App.Configuration;
using ShouTech.Application.Services;
using ShouTech.Domain.Interfaces;
using ShouTech.Infrastructure;

using ShouTech.Domain;
namespace ShouTech.App.Services
{
    /// <summary>Immutable database identity captured by one company scope.</summary>
    public sealed record CompanyDbCtx(string Provider, string Connection);

    /// <summary>
    /// Desktop composition boundary and temporary compatibility facade for legacy services.
    /// </summary>
    public static class AppHost
    {
        private static bool _initialized;
        private static IServiceProvider? _rootProvider;
        private static IServiceScope? _companyScope;

        // Available before Initialize so startup and headless paths can log.
        // The desktop container registers this same instance.
        public static ILogServ Logging { get; private set; } = new LogServ();

        /// <summary>
        /// The numbered error catalog (docs/ERROR_CATALOG.md). Available
        /// before <see cref="Initialize"/> so even startup error paths can
        /// report with a catalog code: AppHost.Errors.Report(code, ex, context).
        /// </summary>
        public static IErrorCatalog Errors { get; } = new ErrorCatalogSvc(() => Localization.GetCurrentLanguage());
        public static VisuId Visual { get; private set; } = new VisuId();
        public static INavServ Navigation { get; private set; } = null!;
        public static IAuthSvc Auth { get; private set; } = new AuthServ();
        public static IDataServ Data { get; private set; } = new DataServ();
        public static ICoCreateSvc CompanyCreation { get; private set; } = new CoCreateSvc();
        public static IPermServ Permissions { get; private set; } = new PermServ();
        public static IBkpServ Backup { get; private set; } = null!;
        public static IConnSvc Connectivity { get; private set; } = null!;
        public static IDevInfoSv DeviceInfo { get; private set; } = null!;
        public static ILicenSvc License { get; private set; } = null!;
        public static EntitlementService Entitlements { get; private set; } = null!;
        public static ISyncSvc Sync { get; private set; } = null!;
        public static IOnlCoord OnlineCoordinator { get; private set; } = null!;

        // Application services
        public static ISessionManager Session { get; private set; } = new SessionManager();
        public static IAuditService Audit { get; private set; } = null!;
        public static JournalService? Journal { get; private set; }
        public static JournalRepository? JournalStore { get; private set; }
        public static BudgetService? Budgets { get; private set; }
        public static QualityService? Quality { get; private set; }
        public static CrmService? Crm { get; private set; }
        public static WarrantyService? Warranties { get; private set; }
        public static CommService? Commissions { get; private set; }
        public static ContractService? Contracts { get; private set; }
        public static RecurService? Recurring { get; private set; }
        public static HrService? Hr { get; private set; }
        public static PosService? Pos { get; private set; }
        public static ProjectService? Projects { get; private set; }
        public static AssetService? Assets { get; private set; }
        public static ReconciliationService? Reconciliation { get; private set; }
        public static PurchaseMatchService? PurchaseMatch { get; private set; }
        public static PurchaseLandedCostService? PurchaseLandedCosts { get; private set; }
        public static PurchaseRequisitionWorkflowService? PurchaseRequisitions { get; private set; }
        public static PurchaseDocumentAttachmentService? PurchaseAttachments { get; private set; }
        public static MasterCardService? MasterCards { get; private set; }
        public static ChequeService? Cheques { get; private set; }
        public static MfgOrderService? Manufacturing { get; private set; }
        public static BomService? Boms { get; private set; }
        public static MfgOpsService? MfgOps { get; private set; }
        public static PlanningService? Planning { get; private set; }
        public static OrderService? Orders { get; private set; }
        public static DefinitionService? Definitions { get; private set; }
        public static OperationsService? Operations { get; private set; }
        public static AccountingStructureRepository? AccountingStructure { get; private set; }
        public static IDatabaseHealth? DatabaseHealth { get; private set; }

        public static ILocSvc Localization =>
            System.Windows.Application.Current is App app
                ? app.Localization
                : _fallbackLocalization.Value;

        // Lazy (docs/STARTUP_PERF_STUDY.md L3): this fallback serves
        // only non-App hosts (tools/harnesses); in the real app every
        // call returns App.Localization, so constructing it eagerly
        // repeated the full catalog load on every launch for nothing.
        private static readonly Lazy<LocSvc> _fallbackLocalization = new(() => new LocSvc());

        /// <summary>
        /// Registers desktop entry-point services in the application's single
        /// Microsoft DI container. App.xaml.cs owns the container lifetime;
        /// Initialize remains a compatibility bootstrap for legacy service
        /// consumers while those services are migrated incrementally.
        /// </summary>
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

        private static string ResolveDatabaseProvider() =>
            AppCfgSvc.Current.ConnectionStrings?
                .FirstOrDefault(item => item.Key.Equals("Default", StringComparison.OrdinalIgnoreCase))
                .Value?.Provider ?? AppCfgSvc.Current.Database?.DefaultProvider ?? "SQLite";

        public static void Initialize(IServiceProvider? serviceProvider = null)
        {
            if (_initialized)
                return;

            _rootProvider = serviceProvider;
            Logging = serviceProvider?.GetRequiredService<ILogServ>() ?? Logging;

            try
            {
                AppCfgSvc.Load();
                Logging.LogFileAccess(
                    "cfg/appset.json",
                    "Application Configuration",
                    success: true);
            }
            catch (System.Exception ex)
            {
                Logging.LogFileAccess(
                    "cfg/appset.json",
                    "Application Configuration",
                    success: false,
                    reason: ex.Message);
            }

            // Visual identity — Light only
            Visual = new VisuId();

            Navigation = serviceProvider?.GetRequiredService<INavServ>() ?? new NavServ(Logging);

            // The desktop container owns the authoritative registrations.
            // The optional null path preserves headless/test compatibility:
            // those hosts continue using the pre-container fallback instances.
            if (serviceProvider is not null)
            {
                Auth = serviceProvider.GetRequiredService<IAuthSvc>();
                Data = serviceProvider.GetRequiredService<IDataServ>();
                CompanyCreation = serviceProvider.GetRequiredService<ICoCreateSvc>();
                Permissions = serviceProvider.GetRequiredService<IPermServ>();
                Session = serviceProvider.GetRequiredService<ISessionManager>();
            }

            if (serviceProvider is null)
            {
            Journal = CreateJournalService();
            Budgets = CreatePhase3Service((provider, connection) => new BudgetService(new BudgetRepository(provider, connection), Permissions.Has), "Budgets");
            Quality = CreatePhase3Service((provider, connection) => new QualityService(new QualityRepository(provider, connection)), "Quality");
            Crm = CreatePhase3Service((provider, connection) => new CrmService(new CrmRepository(provider, connection)), "CRM");
            Warranties = CreatePhase3Service((provider, connection) => new WarrantyService(provider, connection), "Warranties");
            Commissions = CreatePhase3Service((provider, connection) => new CommService(new CommRepository(provider, connection), JournalStore), "Commissions");
            Contracts = CreatePhase3Service((provider, connection) => new ContractService(new ContractRepository(provider, connection)), "Contracts");
            Recurring = CreatePhase3Service((provider, connection) => new RecurService(new RecurRepository(provider, connection), new CommercialDocumentRepository(provider, connection), new OrderDocumentRepository(provider, connection)), "Recurring Sales");
            Hr = CreatePhase3Service((provider, connection) => new HrService(new HrRepository(provider, connection)), "HR");
            Pos = CreatePhase3Service((provider, connection) => new PosService(new PosRepository(provider, connection)), "POS");
            Projects = CreatePhase3Service((provider, connection) => new ProjectService(new ProjectRepository(provider, connection)), "Projects");
            Assets = CreatePhase3Service((provider, connection) => new AssetService(new AssetRepository(provider, connection)), "Fixed Assets");
            Reconciliation = CreatePhase3Service((provider, connection) => new ReconciliationService(new ReconciliationRepository(provider, connection)), "Payment Reconciliation");
            MasterCards = CreatePhase3Service((provider, connection) => new MasterCardService(new MasterCardRepository(provider, connection)), "Master Cards");
            Cheques = CreatePhase3Service((provider, connection) => new ChequeService(new ChequeRepository(provider, connection), JournalStore), "Cheques");
            Manufacturing = CreatePhase3Service((provider, connection) => new MfgOrderService(new MfgOrderRepository(provider, connection)), "Manufacturing Orders");
            Boms = CreatePhase3Service((provider, connection) => new BomService(new BomRepository(provider, connection)), "Bills of Materials");
            MfgOps = CreatePhase3Service((provider, connection) => new MfgOpsService(new MfgOpsRepository(provider, connection)), "Manufacturing Operations");
            Planning = CreatePhase3Service((provider, connection) => new PlanningService(new PlanningRepository(provider, connection)), "Manufacturing Planning");
            Orders = CreatePhase3Service((provider, connection) => CreateOrderService(provider, connection), "Orders");
            PurchaseRequisitions = CreatePhase3Service((provider, connection) => new PurchaseRequisitionWorkflowService(new PurchaseRequisitionWorkflowRepository(provider, connection), Orders!, Permissions.Has), "Purchase Requisitions");
            Definitions = CreatePhase3Service((provider, connection) => new DefinitionService(new DefinitionRepository(provider, connection)), "Definitions");
            Operations = CreatePhase3Service((provider, connection) => new OperationsService(
                new OperationsRepository(provider, connection),
                async (company, from, reason, user, ct) =>
                {
                    // Recalculate Costs engine (B5), bound to the same
                    // provider/connection as the operations repository.
                    var result = await new StockRecalculationService(provider, connection)
                        .RecalculateAsync(company, null, null, from, reason, user, ct);
                    return new ShouTech.Domain.Entities.RecalculationOutcome(
                        result.JobId, result.MovementsReplayed, result.ValueDelta);
                },
                (company, from, to, ct) => new StockRecalculationService(provider, connection)
                    .PreviewAsync(company, null, null, from, to, ct),
                (company, from, to, reason, user, entryDate, preview, ct) => new StockRecalculationService(provider, connection)
                    .ApplyAsync(company, null, null, from, to, reason, user, entryDate, preview, ct),
                (company, ct) => new StockRecalculationService(provider, connection)
                    .GetOpenPeriodRangeAsync(company, ct)), "Operations");
            AccountingStructure = CreateAccountingStructureRepository();
            DatabaseHealth = CreateDatabaseHealth();
            }

            if (serviceProvider is not null)
            {
                Connectivity = serviceProvider.GetRequiredService<IConnSvc>();
                DeviceInfo = serviceProvider.GetRequiredService<IDevInfoSv>();
                License = serviceProvider.GetRequiredService<ILicenSvc>();
                Entitlements = serviceProvider.GetRequiredService<EntitlementService>();
                Sync = serviceProvider.GetRequiredService<ISyncSvc>();
                Backup = serviceProvider.GetRequiredService<IBkpServ>();
                OnlineCoordinator = serviceProvider.GetRequiredService<IOnlCoord>();
                Audit = serviceProvider.GetRequiredService<IAuditService>();
            }
            else
            {
                Connectivity = new ConnServ(Logging);
                DeviceInfo = new DevInfoSv(Logging);
                License = new LicenSvc(Logging, DeviceInfo);
                Entitlements = EntitlementService.CreateDefault(Logging, DeviceInfo);
                Sync = new SyncServ(Logging, DeviceInfo);
                Backup = new BkpServ(Logging, DeviceInfo, Sync, Permissions);
                OnlineCoordinator = new OnlCoord(
                    Connectivity,
                    License,
                    Backup,
                    Sync,
                    DeviceInfo,
                    Logging);
                Audit = new AuditService(Logging);
            }
            if (serviceProvider is null)
            {
            PurchaseAttachments = CreatePhase3Service((provider, connection) => new PurchaseDocumentAttachmentService(new PurchaseDocumentAttachmentRepository(provider, connection), Orders!, Permissions.Has, (user, action, details) => Audit.LogUserActionAsync(user, action, details)), "Purchase Attachments");
            PurchaseMatch = CreatePhase3Service((provider, connection) => new PurchaseMatchService(
                new PurchaseMatchPolicyRepository(provider, connection),
                Permissions.Has,
                (user, action, details) => Audit.LogUserActionAsync(user, action, details)), "Purchase Match Controls");
            PurchaseLandedCosts = CreatePhase3Service((provider, connection) => new PurchaseLandedCostService(new PurchaseLandedCostRepository(provider, connection), Permissions.Has), "Purchase Landed Costs");
            }

            // Initialize visual identity.
            // VisuId handles the visual resources and saved accent color.
            Visual.Initialize();

            var connectionString = DatabaseRuntime.GetConnectionString();

            Logging.LogFileAccess(
                "SHOUTECH_CONNECTION_STRING",
                "Database Connection",
                success: !string.IsNullOrWhiteSpace(connectionString),
                reason: string.IsNullOrWhiteSpace(connectionString)
                    ? "not configured"
                    : null);

            _initialized = true;

            if (serviceProvider is not null)
                RebindDatabaseContext();

            Logging.LogInfo(
                "AppHost",
                "Services initialized (offline-first)");

            // Register system startup audit
            _ = Audit.LogSystemStartAsync();
        }

        /// <summary>
        /// Rebinds every connection-bound service to the CURRENT runtime
        /// database. Each company has its own database (ComWin's
        /// ConfigureRuntimeDatabase rewrites the "Default" connection when
        /// the shell switches company and then calls this method), while
        /// Journal / Projects / Assets / Reconciliation /
        /// AccountingStructure / DatabaseHealth capture their connection at
        /// construction — without this rebind they would keep reading and
        /// writing the PREVIOUS company's database after a switch. All
        /// other services (Data, Auth, Permissions, backup/export) resolve
        /// DatabaseRuntime.GetConnectionString() per call and need no
        /// rebind. Never throws: a failed rebind leaves the affected
        /// services null and their windows report it honestly.
        /// </summary>
        public static void RebindDatabaseContext()
        {
            if (!_initialized)
                return;

            if (_rootProvider is not null)
            {
                RebindCompanyScope();
                return;
            }

            try
            {
                Journal = CreateJournalService();
                Budgets = CreatePhase3Service((provider, connection) => new BudgetService(new BudgetRepository(provider, connection), Permissions.Has), "Budgets");
                Quality = CreatePhase3Service((provider, connection) => new QualityService(new QualityRepository(provider, connection)), "Quality");
                Crm = CreatePhase3Service((provider, connection) => new CrmService(new CrmRepository(provider, connection)), "CRM");
            Warranties = CreatePhase3Service((provider, connection) => new WarrantyService(provider, connection), "Warranties");
            Commissions = CreatePhase3Service((provider, connection) => new CommService(new CommRepository(provider, connection), JournalStore), "Commissions");
            Contracts = CreatePhase3Service((provider, connection) => new ContractService(new ContractRepository(provider, connection)), "Contracts");
            Recurring = CreatePhase3Service((provider, connection) => new RecurService(new RecurRepository(provider, connection), new CommercialDocumentRepository(provider, connection), new OrderDocumentRepository(provider, connection)), "Recurring Sales");
            Hr = CreatePhase3Service((provider, connection) => new HrService(new HrRepository(provider, connection)), "HR");
            Pos = CreatePhase3Service((provider, connection) => new PosService(new PosRepository(provider, connection)), "POS");
                Projects = CreatePhase3Service((provider, connection) => new ProjectService(new ProjectRepository(provider, connection)), "Projects");
                Assets = CreatePhase3Service((provider, connection) => new AssetService(new AssetRepository(provider, connection)), "Fixed Assets");
                Reconciliation = CreatePhase3Service((provider, connection) => new ReconciliationService(new ReconciliationRepository(provider, connection)), "Payment Reconciliation");
                Manufacturing = CreatePhase3Service((provider, connection) => new MfgOrderService(new MfgOrderRepository(provider, connection)), "Manufacturing Orders");
                Boms = CreatePhase3Service((provider, connection) => new BomService(new BomRepository(provider, connection)), "Bills of Materials");
                MfgOps = CreatePhase3Service((provider, connection) => new MfgOpsService(new MfgOpsRepository(provider, connection)), "Manufacturing Operations");
                Planning = CreatePhase3Service((provider, connection) => new PlanningService(new PlanningRepository(provider, connection)), "Manufacturing Planning");
                Orders = CreatePhase3Service((provider, connection) => CreateOrderService(provider, connection), "Orders");
            PurchaseRequisitions = CreatePhase3Service((provider, connection) => new PurchaseRequisitionWorkflowService(new PurchaseRequisitionWorkflowRepository(provider, connection), Orders!, Permissions.Has), "Purchase Requisitions");
                PurchaseAttachments = CreatePhase3Service((provider, connection) => new PurchaseDocumentAttachmentService(new PurchaseDocumentAttachmentRepository(provider, connection), Orders!, Permissions.Has, (user, action, details) => Audit.LogUserActionAsync(user, action, details)), "Purchase Attachments");
                PurchaseMatch = CreatePhase3Service((provider, connection) => new PurchaseMatchService(
                    new PurchaseMatchPolicyRepository(provider, connection),
                    Permissions.Has,
                    (user, action, details) => Audit.LogUserActionAsync(user, action, details)), "Purchase Match Controls");
                PurchaseLandedCosts = CreatePhase3Service((provider, connection) => new PurchaseLandedCostService(new PurchaseLandedCostRepository(provider, connection), Permissions.Has), "Purchase Landed Costs");
                AccountingStructure = CreateAccountingStructureRepository();
                DatabaseHealth = CreateDatabaseHealth();

                Logging.LogInfo(
                    "AppHost",
                    $"Database context rebound to the current company database (company '{AppState.CurrentCompanyCode}').");
            }
            catch (Exception exL146)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL146, "AppHost.RebindDatabaseContext");
                // Intentionally ignored.
            }
        }


        private static void RebindCompanyScope()
        {
            var connection = ResolveDatabaseConnection();
            if (string.IsNullOrWhiteSpace(connection))
            {
                DisposeCompanyScope();
                Logging.LogWarning("AppHost", "Company services are unavailable until a company database is selected.");
                return;
            }

            IServiceScope? next = null;
            try
            {
                next = _rootProvider!.GetRequiredService<IServiceScopeFactory>().CreateScope();
                var sp = next.ServiceProvider;

                var journalStore = sp.GetRequiredService<JournalRepository>();
                var journal = sp.GetRequiredService<JournalService>();
                var budgets = sp.GetRequiredService<BudgetService>();
                var quality = sp.GetRequiredService<QualityService>();
                var crm = sp.GetRequiredService<CrmService>();
                var warranties = sp.GetRequiredService<WarrantyService>();
                var commissions = sp.GetRequiredService<CommService>();
                var contracts = sp.GetRequiredService<ContractService>();
                var recurring = sp.GetRequiredService<RecurService>();
                var hr = sp.GetRequiredService<HrService>();
                var pos = sp.GetRequiredService<PosService>();
                var projects = sp.GetRequiredService<ProjectService>();
                var assets = sp.GetRequiredService<AssetService>();
                var reconciliation = sp.GetRequiredService<ReconciliationService>();
                var masterCards = sp.GetRequiredService<MasterCardService>();
                var cheques = sp.GetRequiredService<ChequeService>();
                var manufacturing = sp.GetRequiredService<MfgOrderService>();
                var boms = sp.GetRequiredService<BomService>();
                var mfgOps = sp.GetRequiredService<MfgOpsService>();
                var planning = sp.GetRequiredService<PlanningService>();
                var orders = sp.GetRequiredService<OrderService>();
                var requisitions = sp.GetRequiredService<PurchaseRequisitionWorkflowService>();
                var definitions = sp.GetRequiredService<DefinitionService>();
                var operations = sp.GetRequiredService<OperationsService>();
                var attachments = sp.GetRequiredService<PurchaseDocumentAttachmentService>();
                var purchaseMatch = sp.GetRequiredService<PurchaseMatchService>();
                var landedCosts = sp.GetRequiredService<PurchaseLandedCostService>();
                var accounting = sp.GetRequiredService<AccountingStructureRepository>();
                var health = sp.GetRequiredService<IDatabaseHealth>();

                var previous = _companyScope;
                _companyScope = next;
                next = null;

                JournalStore = journalStore;
                Journal = journal;
                Budgets = budgets;
                Quality = quality;
                Crm = crm;
                Warranties = warranties;
                Commissions = commissions;
                Contracts = contracts;
                Recurring = recurring;
                Hr = hr;
                Pos = pos;
                Projects = projects;
                Assets = assets;
                Reconciliation = reconciliation;
                MasterCards = masterCards;
                Cheques = cheques;
                Manufacturing = manufacturing;
                Boms = boms;
                MfgOps = mfgOps;
                Planning = planning;
                Orders = orders;
                PurchaseRequisitions = requisitions;
                Definitions = definitions;
                Operations = operations;
                PurchaseAttachments = attachments;
                PurchaseMatch = purchaseMatch;
                PurchaseLandedCosts = landedCosts;
                AccountingStructure = accounting;
                DatabaseHealth = health;

                previous?.Dispose();
                Logging.LogInfo("AppHost",
                    $"Company DI scope bound to provider '{ResolveDatabaseProvider()}' for '{AppState.CurrentCompanyCode}'.");
            }
            catch (Exception ex)
            {
                next?.Dispose();
                DisposeCompanyScope();
                Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AppHost.RebindCompanyScope");
            }
        }

        /// <summary>
        /// Fails the current company-open operation if its database-bound
        /// services could not be bound to the selected company's connection.
        /// </summary>
        public static void RequireCompanyScope()
        {
            if (_rootProvider is not null && _companyScope is null)
                throw new InvalidOperationException(
                    "The selected company's database services could not be initialized. Check the database connection and try again.");
        }

        /// <summary>Resolves a company-bound object from the active company scope.</summary>
        public static T ResolveCompanyService<T>() where T : notnull
        {
            var scope = _companyScope ?? throw new InvalidOperationException(
                "No company service scope is active. Select a company before opening this window.");
            return scope.ServiceProvider.GetRequiredService<T>();
        }

        /// <summary>Resolves a keyed company-bound object from the active scope.</summary>
        public static T ResolveCompanyService<T>(object key) where T : notnull
        {
            var scope = _companyScope ?? throw new InvalidOperationException(
                "No company service scope is active. Select a company before opening this window.");
            return scope.ServiceProvider.GetRequiredKeyedService<T>(key);
        }

        /// <summary>Releases all services and repositories owned by the active company scope.</summary>
        public static void DisposeCompanyScope()
        {
            var scope = _companyScope;
            _companyScope = null;
            ClearCompanyServices();
            scope?.Dispose();
        }

        private static void ClearCompanyServices()
        {
            Journal = null;
            JournalStore = null;
            Budgets = null;
            Quality = null;
            Crm = null;
            Warranties = null;
            Commissions = null;
            Contracts = null;
            Recurring = null;
            Hr = null;
            Pos = null;
            Projects = null;
            Assets = null;
            Reconciliation = null;
            PurchaseMatch = null;
            PurchaseLandedCosts = null;
            PurchaseRequisitions = null;
            PurchaseAttachments = null;
            MasterCards = null;
            Cheques = null;
            Manufacturing = null;
            Boms = null;
            MfgOps = null;
            Planning = null;
            Orders = null;
            Definitions = null;
            Operations = null;
            AccountingStructure = null;
            DatabaseHealth = null;
        }

        private static JournalService? CreateJournalService()
        {
            var connection = ResolveDatabaseConnection();

            if (string.IsNullOrWhiteSpace(connection))
            {
                connection =
                    AppCfgSvc.Current.ConnectionStrings?
                        .Values
                        .FirstOrDefault()?
                        .ConnectionString;
            }

            if (string.IsNullOrWhiteSpace(connection))
            {
                Logging.LogWarning(
                    "AppHost",
                    "Journal persistence is unavailable: no database connection configured.");

                return null;
            }

            var provider = AppCfgSvc.Current.ConnectionStrings?
                .FirstOrDefault(item => item.Key.Equals("Default", System.StringComparison.OrdinalIgnoreCase))
                .Value?.Provider ?? AppCfgSvc.Current.Database?.DefaultProvider ?? "SQLite";

            try
            {
                JournalStore = new JournalRepository(provider, connection);
                return new JournalService(JournalStore);
            }
            catch (System.Exception ex)
            {
                Logging.LogWarning("AppHost", $"Journal persistence could not be initialized: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// OrderService factory with the Phase 09 commission hook wired:
        /// after a chain sales invoice posts, commission entries are
        /// generated through CommService. FAIL-SOFT by design — the hook
        /// catches and reports every failure itself, because a commission
        /// problem must never break invoice posting.
        /// </summary>
        private static OrderService CreateOrderService(string provider, string connection)
        {
            var orders = new OrderService(
                new OrderDocumentRepository(provider, connection),
                new CommercialDocumentRepository(provider, connection));
            orders.CommissionHook = async (companyKey, docId, userId, cancellationToken) =>
            {
                try
                {
                    if (Commissions is not null)
                        await Commissions.GenerateForInvoiceAsync(companyKey, docId, userId, cancellationToken);
                }
                catch (System.Exception ex)
                {
                    Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AppHost.CommissionHook");
                }
            };
            return orders;
        }

        /// <summary>
        /// Shared factory for the Phase 3 module services (Projects, Fixed
        /// Assets, Payment Reconciliation): resolves the active database
        /// connection/provider exactly like the journal factory and never
        /// throws during startup - a missing database leaves the service null
        /// and the corresponding window reports it honestly.
        /// </summary>
        private static TService? CreatePhase3Service<TService>(
            Func<string, string, TService> factory, string name) where TService : class
        {
            var connection = ResolveDatabaseConnection();
            if (string.IsNullOrWhiteSpace(connection))
            {
                Logging.LogWarning("AppHost", $"{name} persistence is unavailable: no database connection configured.");
                return null;
            }

            var provider = AppCfgSvc.Current.ConnectionStrings?
                .FirstOrDefault(item => item.Key.Equals("Default", System.StringComparison.OrdinalIgnoreCase))
                .Value?.Provider ?? AppCfgSvc.Current.Database?.DefaultProvider ?? "SQLite";
            try
            {
                return factory(provider, connection);
            }
            catch (System.Exception ex)
            {
                Logging.LogWarning("AppHost", $"{name} persistence could not be initialized: {ex.Message}");
                return null;
            }
        }

        private static AccountingStructureRepository? CreateAccountingStructureRepository()
        {
            var connection = ResolveDatabaseConnection();
            if (string.IsNullOrWhiteSpace(connection))
                return null;

            var provider = AppCfgSvc.Current.ConnectionStrings?
                .FirstOrDefault(item => item.Key.Equals("Default", System.StringComparison.OrdinalIgnoreCase))
                .Value?.Provider ?? AppCfgSvc.Current.Database?.DefaultProvider ?? "SQLite";
            try
            {
                return new AccountingStructureRepository(provider, connection);
            }
            catch (System.Exception ex)
            {
                Logging.LogWarning("AppHost", $"Accounting structure services could not be initialized: {ex.Message}");
                return null;
            }
        }

        private static DatabaseHealth? CreateDatabaseHealth()
        {
            var connection = ResolveDatabaseConnection();
            if (string.IsNullOrWhiteSpace(connection))
                return null;

            var provider = AppCfgSvc.Current.ConnectionStrings?
                .FirstOrDefault(item => item.Key.Equals("Default", System.StringComparison.OrdinalIgnoreCase))
                .Value?.Provider ?? AppCfgSvc.Current.Database?.DefaultProvider ?? "SQLite";
            return new DatabaseHealth(provider, connection);
        }

        private static string? ResolveDatabaseConnection()
        {
            var connection =
                AppCfgSvc.Current.ConnectionStrings?
                    .FirstOrDefault(item =>
                        item.Key.Equals(
                            "Default",
                            System.StringComparison.OrdinalIgnoreCase))
                    .Value?
                    .ConnectionString;

            var raw = string.IsNullOrWhiteSpace(connection)
                ? AppCfgSvc.Current.ConnectionStrings?
                    .Values
                    .FirstOrDefault()?
                    .ConnectionString
                : connection;

            // Phase 4: repositories receive centrally prepared connection
            // strings (SQLite foreign-keys pragma; PostgreSQL SSL mode from
            // SHOUTECH_PG_SSLMODE) — same preparation as DatabaseRuntime.
            return DatabaseRuntime.PrepareConnectionString(raw);
        }
    }

    public static class AppServiceHost
    {
        public static ILogServ Logging => AppHost.Logging;
        public static IErrorCatalog Errors => AppHost.Errors;
        public static VisuId Visual => AppHost.Visual;
        public static INavServ Navigation => AppHost.Navigation;
        public static IAuthSvc Auth => AppHost.Auth;
        public static IDataServ Data => AppHost.Data;
        public static ICoCreateSvc CompanyCreation => AppHost.CompanyCreation;
        public static IPermServ Permissions => AppHost.Permissions;
        public static IBkpServ Backup => AppHost.Backup;
        public static IConnSvc Connectivity => AppHost.Connectivity;
        public static IDevInfoSv DeviceInfo => AppHost.DeviceInfo;
        public static ILicenSvc License => AppHost.License;
        public static ISyncSvc Sync => AppHost.Sync;
        public static IOnlCoord OnlineCoordinator => AppHost.OnlineCoordinator;
        public static ISessionManager Session => AppHost.Session;
        public static IAuditService Audit => AppHost.Audit;
        public static JournalService? Journal => AppHost.Journal;
        public static BudgetService? Budgets => AppHost.Budgets;
        public static QualityService? Quality => AppHost.Quality;
        public static CrmService? Crm => AppHost.Crm;
        public static WarrantyService? Warranties => AppHost.Warranties;
        public static CommService? Commissions => AppHost.Commissions;
        public static ContractService? Contracts => AppHost.Contracts;
        public static HrService? Hr => AppHost.Hr;
        public static PosService? Pos => AppHost.Pos;
        public static ProjectService? Projects => AppHost.Projects;
        public static AssetService? Assets => AppHost.Assets;
        public static ReconciliationService? Reconciliation => AppHost.Reconciliation;
        public static PurchaseMatchService? PurchaseMatch => AppHost.PurchaseMatch;
        public static PurchaseLandedCostService? PurchaseLandedCosts => AppHost.PurchaseLandedCosts;
        public static MasterCardService? MasterCards => AppHost.MasterCards;
        public static ChequeService? Cheques => AppHost.Cheques;
        public static MfgOrderService? Manufacturing => AppHost.Manufacturing;
        public static BomService? Boms => AppHost.Boms;
        public static MfgOpsService? MfgOps => AppHost.MfgOps;
        public static PlanningService? Planning => AppHost.Planning;
        public static OrderService? Orders => AppHost.Orders;
        public static PurchaseRequisitionWorkflowService? PurchaseRequisitions => AppHost.PurchaseRequisitions;
        public static PurchaseDocumentAttachmentService? PurchaseAttachments => AppHost.PurchaseAttachments;
        public static DefinitionService? Definitions => AppHost.Definitions;
        public static OperationsService? Operations => AppHost.Operations;
        public static AccountingStructureRepository? AccountingStructure => AppHost.AccountingStructure;
        public static IDatabaseHealth? DatabaseHealth => AppHost.DatabaseHealth;
        public static ILocSvc Localization => AppHost.Localization;

        public static void Initialize() => AppHost.Initialize();
    }

    public static class LanguageDirectionService
    {
        public const string DefaultLanguageCode =
            LangDirSv.DefaultLanguageCode;

        public static bool IsRtl(string? languageCode) =>
            LangDirSv.IsRtl(languageCode);

        public static FlowDirection GetFlowDirection(
            string? languageCode) =>
            LangDirSv.GetFlowDirection(languageCode);

        public static void ApplyCulture(string languageCode) =>
            LangDirSv.ApplyCulture(languageCode);

        public static void ApplyToWindow(
            Window window,
            string? languageCode = null) =>
            LangDirSv.ApplyToWindow(window, languageCode);

        public static void ApplyToAllWindows(string languageCode) =>
            LangDirSv.ApplyToAllWindows(languageCode);

        public static string NormalizeLanguageCode(
            string? languageCode) =>
            LangDirSv.NormalizeLanguageCode(languageCode);

        // ═══════════════════════════════════════════════════════════
        // v0.2.0 additions — Company switch
        // ═══════════════════════════════════════════════════════════
    }
}

