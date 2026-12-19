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
    public static partial class AppHost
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
        private static string ResolveDatabaseProvider() => DatabaseRuntime.GetProvider();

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
                Logging.LogWarning(
                    "AppHost",
                    "Journal persistence is unavailable: no database connection configured.");

                return null;
            }

            var provider = DatabaseRuntime.GetProvider();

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

            var provider = DatabaseRuntime.GetProvider();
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

            var provider = DatabaseRuntime.GetProvider();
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
                            StringComparison.OrdinalIgnoreCase))
                    .Value?
                    .ConnectionString;

            // The company-selected Default entry is the only authoritative
            // connection. Never substitute an arbitrary provider entry or
            // process environment value when it is missing.
            return DatabaseRuntime.PrepareConnectionString(connection);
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

