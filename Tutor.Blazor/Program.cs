using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MindAttic.Authentication.Web;
using MindAttic.Legion;
using MindAttic.Vault.Configuration;
using MindAttic.Vault.DependencyInjection;
using Tutor.Core.Data;
using Tutor.Core.Services;
using Tutor.Core.Services.Abstractions;
using Tutor.Core.Services.Auth;
using Tutor.Core.Services.Logging;
using Tutor.Core.Services.Packaging;
using Tutor.Core.Services.Queue;
using Tutor.Blazor.Components;
using Tutor.Blazor.Hosting;
using Tutor.Blazor.Services;
using Tutor.Ingestion.Ocr;
using Tutor.Ingestion.Parsers;

var builder = WebApplication.CreateBuilder(args);

// LAMP (TUT-T31): `--write-settings-manifest` seeds Tutor's Vault settings (importing today's values
// once, including any MindAttic:Auth options still in configuration) and writes the manifest
// MindAttic.Vault.Desktop renders, then exits without starting the server.
if (args.Any(a => string.Equals(a, MindAttic.Vault.Settings.Manifest.SettingsManifestCommand.Switch, StringComparison.OrdinalIgnoreCase)))
{
    TutorSettingsSource.Open(builder.Configuration);
    if (MindAttic.Vault.Settings.Manifest.SettingsManifestCommand.TryRun<TutorSettings>(args)) return;
}

// Cloud-native configuration chain. Layered so existing dev workflows keep working:
//   AddJsonFile (already added by WebApplicationBuilder for appsettings.json).
//   AddMindAtticVaultFiles surfaces %APPDATA%\MindAttic\LLM\providers.json on dev
//     machines — the single local source of truth for credentials.
//   AddEnvironmentVariables (already present) picks up App Service Application Settings
//     and Azure Key Vault references in production.
// "Security" is the MindAttic.Authentication trust domain (pepper, bootstrap-token,
// reset-token-key); it is NOT in the default bucket list, so it must be named explicitly
// or the auth secrets never bind and AuthBootstrapper fail-closes. "Notifications" carries the SMTP
// settings (email:{smtpHost,smtpPort,username,password,from}) the auth library uses to deliver
// password-reset/security-alert email; without them it logs a startup warning and mail is not sent.
builder.Configuration
    .AddMindAtticVaultFiles(o => o.Buckets = new[] { "LLM", "Security", "Notifications" });

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// MindAttic.Vault's resolver still supplies the optional per-provider model names; keys go through
// TutorKeys (KeySelector over configuration, then the shared %APPDATA%\MindAttic\LLM lists).
builder.Services.AddMindAtticVault(builder.Configuration);

// LAMP (TUT-T31): Tutor's app-level settings live in MindAttic Vault (edited only in
// MindAttic.Vault.Desktop). A deployed host reads MindAttic:Settings:Tutor from configuration
// (App Configuration); on this machine the Vault file is used, importing today's values from the old
// secure-preferences.json / storage.settings.json once. Keys come from Vault's shared named lists;
// a per-app "tutor-*" key copy left from before moves into the shared list as Tutor's active key.
var tutorSettings = TutorSettingsSource.Open(builder.Configuration);
// After the one-time import: every Vault settings file and named key as one IConfiguration tree
// (MindAttic:Settings:Tutor:*), reloaded when Vault.Desktop saves, so the auth stack below binds its
// options from Tutor's Vault tab. A deployed host gets the same names from App Configuration. It sits below the
// environment variables, so an env var / App Service setting still overrides the local Vault file (TUT-T35).
TutorSettingsSource.AddVaultConfigurationBelowEnvironment(builder.Configuration, o => o.ReloadOnChange = true);
StorageSettings.Source = tutorSettings;
MindAttic.Vault.Credentials.KeyImporter.ImportAppScopedFor(TutorSettings.AppId);
builder.Services.AddSingleton(tutorSettings);
builder.Services.AddSingleton(new TutorKeys(builder.Configuration.CreateKeySelector(TutorKeys.ClassifyLegionFailure)));

// MindAttic.Legion — universal LLM-call client. Owns endpoints, auth headers,
// retry/backoff, and circuit breaker for every supported provider. Tutor's
// per-provider services (Claude, OpenAI, …) delegate the wire transport here.
builder.Services.AddLegionClient();

// Platform abstractions
builder.Services.AddSingleton<ISecurePreferences, BlazorSecurePreferences>();
builder.Services.AddSingleton<IAppDataPathProvider, BlazorAppDataPathProvider>();
builder.Services.AddSingleton<IFilePickerService, BlazorFilePickerService>();

// Register OpenAI configuration and service. MaxTokens is raised from the
// 2000-token default because ConceptMapService.ExtractConceptsAsync asks the
// model to emit a full JSON document of every concept in a chunk. On dense
// content (e.g. a full book) the response truncates around the default cap
// and produces unparseable output — surfaced upstream as the misleading
// "no concepts extracted" error. gpt-4.1-mini supports up to 16,384 output
// tokens; we leave a small buffer.
builder.Services.AddSingleton(sp =>
{
    var prefs = sp.GetRequiredService<ISecurePreferences>();
    return new OpenAIOptions(prefs) { Model = "gpt-4.1-mini", MaxTokens = 16000 };
});

// OpenAI + Claude services delegate transport to LegionClient — they no longer
// own an HttpClient. Register them as singletons so the conversation history
// (held by OpenAIService) survives across requests.
builder.Services.AddSingleton<OpenAIService>();
builder.Services.AddSingleton<ClaudeService>();

// DeepSeek + Gemini services delegate transport to LegionClient — they no longer
// own an HttpClient. Singletons so any in-class state survives across requests.
builder.Services.AddSingleton<DeepSeekService>();
builder.Services.AddSingleton<GeminiService>();

// LLM router - routes to the user's selected provider
builder.Services.AddSingleton<LlmServiceRouter>();
// Per-user LLM ceiling (TUT-T59): the router and EmbeddingService count every request against the signed-in
// caller, who is set per circuit activity by LlmCallerCircuitHandler. Limits are Vault settings.
builder.Services.AddSingleton<LlmUsageLimiter>();
builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, LlmCallerCircuitHandler>());
builder.Services.AddSingleton<ILlmService>(sp => sp.GetRequiredService<LlmServiceRouter>());

// Embedding service for RAG — wire transport delegated to LegionClient.
builder.Services.AddSingleton<EmbeddingService>();

// Content formatter service for auto-formatting imports
builder.Services.AddSingleton<ContentFormatterService>();

// Chunking service for splitting content
builder.Services.AddSingleton<ChunkingService>();
builder.Services.AddSingleton<IIngestionPaths, TutorIngestionPaths>();

// LSH service for locality-sensitive hashing (semantic signatures)
builder.Services.AddSingleton<LSHService>();

// SimHash service for lexical fingerprinting
builder.Services.AddSingleton<SimHashService>();

// Vector store service for storing/searching embeddings
builder.Services.AddSingleton<VectorStoreService>();

// Instructions service
builder.Services.AddSingleton<InstructionsService>();

// Settings service
builder.Services.AddSingleton<SettingsService>();

// Theme service
builder.Services.AddSingleton<ThemeService>();

// App UI state service (per-circuit navigation state — scoped so each connected
// user gets their own activeTab/sideNavNodes/selectedNodeId instead of sharing
// one instance across every circuit) (TUT-T144)
builder.Services.AddScoped<AppUiState>();

// Side nav service (populates side navigation) — scoped because it depends on
// the now-scoped AppUiState (TUT-T144)
builder.Services.AddScoped<SideNavService>();

// File-based resource storage service
builder.Services.AddSingleton<FileResourceService>();

// Course service (manages courses and resources)
builder.Services.AddSingleton<CourseService>();

// Core Concept service
builder.Services.AddSingleton<CoreConceptService>();

// Concept autocomplete service (search suggestions)
builder.Services.AddSingleton<ConceptAutoCompleteService>();

// Concept extraction service (LLM-based concept discovery)
builder.Services.AddSingleton<ConceptExtractionService>();

// Concept correlation service (relationship discovery)
builder.Services.AddSingleton<ConceptCorrelationService>();

// Knowledge graph service (graph management and persistence)
builder.Services.AddSingleton<KnowledgeGraphService>();

// User progress service (learning progress tracking)
builder.Services.AddSingleton<UserProgressService>();

// Learning path service (mastery-gated spiral progression + exam eligibility)
builder.Services.AddSingleton<LearningPathService>();

// Final exam service (comprehensive assessment + course completion). Scoped because it
// delegates to QuizService's circuit-scoped session (TUT-T152).
builder.Services.AddScoped<FinalExamService>();

// Certificate of completion (unsigned today; ICertificateAuthority is the signing seam)
builder.Services.AddSingleton<ICertificateAuthority, LocalCertificateAuthority>();
builder.Services.AddSingleton<CertificateService>();

// ConceptMap storage service (persistence for individual ConceptMaps)
builder.Services.AddSingleton<ConceptMapStorageService>();

// ConceptMap collection service (manages collections for courses)
builder.Services.AddSingleton<ConceptMapCollectionService>();

// Course structure storage service (persistence for CourseStructures)
builder.Services.AddSingleton<CourseStructureStorageService>();

// Concept map service (builds ConceptMap from Resources)
builder.Services.AddSingleton<ConceptMapService>();

// Orphan concept linker service (detects and links disconnected concepts)
builder.Services.AddSingleton<OrphanConceptLinkerService>();

// Dynamic concept expansion service (expands concepts from user queries)
builder.Services.AddSingleton<DynamicConceptExpansionService>();

// Concept merge service (detects and merges duplicate/similar concepts)
builder.Services.AddSingleton<ConceptMergeService>();

// Course ConceptMap service (manages course-specific merged maps)
builder.Services.AddSingleton<CourseConceptMapService>();

// Section content service (generates hierarchical sections with content)
builder.Services.AddSingleton<SectionContentService>();

// Course structure service (generates learning path from ConceptMap)
builder.Services.AddSingleton<CourseStructureService>();

// OCR for scanned PDFs — same registration as Tutor.Cli; goes silent (text-only extraction)
// when Tesseract's native libs or trained data are missing.
builder.Services.AddSingleton<IPdfOcrService, TesseractPdfOcrService>();

// Book parsers — the same set as Tutor.Cli, so a document parses identically through either
// front door. ParserRegistry picks them up via IEnumerable<IBookParser>.
builder.Services.AddSingleton<IBookParser, TxtBookParser>();
builder.Services.AddSingleton<IBookParser, HtmlBookParser>();
builder.Services.AddSingleton<IBookParser, EpubBookParser>();
builder.Services.AddSingleton<IBookParser, PdfBookParser>();
builder.Services.AddSingleton<IBookParser, DocxBookParser>();
builder.Services.AddSingleton<IBookParser, MobiBookParser>();
builder.Services.AddSingleton<IBookParser, LibreOfficeBookParser>();
builder.Services.AddSingleton<ParserRegistry>();

// Resource processing service (async pipeline with throttling)
builder.Services.AddSingleton<ResourceProcessingService>();

// Knowledge graph build service (async graph building with queue)
builder.Services.AddSingleton<KnowledgeGraphBuildService>();

// Bridges Log.Info/Warn/Error/... (unchanged call sites) into the shared MindAttic.Log pipeline —
// the one place log entries are persisted; see MindAtticLogBridge's own doc comment.
builder.Services.AddSingleton<MindAtticLogBridge>();

// Background queue services
builder.Services.AddSingleton<BackgroundQueueStorageService>();
builder.Services.AddSingleton<ResourceUploadTaskHandler>();
builder.Services.AddSingleton<ResourceFormatTaskHandler>();
builder.Services.AddSingleton<ConceptMapBuildTaskHandler>();
builder.Services.AddSingleton<CourseStructureBuildTaskHandler>();

// --- Auth: the unified, Vault-backed MindAttic.Authentication engine, replacing the interim
//     in-memory LocalAuthController/AuthenticationService singletons. Tutor's FIRST SQL database
//     (auth-only); courses/progress stay JSON. MaPolicies.Admin = role, plus amr=mfa when Tutor's Vault setting
//     auth.Mfa.RequireForAdmin is on (seed default off; /mfa and /account/mfa/setup exist, TUT-T59). ---
var authConnectionString =
    builder.Configuration.GetConnectionString("TutorAuth")
    ?? Environment.GetEnvironmentVariable("ConnectionStrings__TutorAuth")
    ?? TutorAuthDbContextFactory.DefaultConnectionString;
builder.Services.AddDbContext<TutorAuthDbContext>(o => o.UseSqlServer(authConnectionString, sql => sql.EnableRetryOnFailure()));   // scoped IAuthDataContext
builder.Services.AddMindAtticAuthentication<TutorAuthDbContext>(builder.Configuration, o =>
{
    o.AppName = "Tutor";                                   // per-app Data Protection trust boundary
    o.SettingsSection = TutorSettings.AuthSettingsSection;  // LAMP: auth options from Tutor's Vault tab
    o.IsProduction = !builder.Environment.IsDevelopment();
    if (o.IsProduction)
    {
        o.ConfigureDataProtection = dp =>
        {
            var cred = new Azure.Identity.DefaultAzureCredential();
            var blobUri = builder.Configuration["DataProtection:BlobUri"]
                ?? throw new InvalidOperationException("DataProtection:BlobUri is required in production.");
            var kvKeyId = builder.Configuration["DataProtection:KeyVaultKeyId"]
                ?? throw new InvalidOperationException("DataProtection:KeyVaultKeyId is required in production.");
            dp.PersistKeysToAzureBlobStorage(new Uri(blobUri), cred)
              .ProtectKeysWithAzureKeyVault(new Uri(kvKeyId), cred);
        };
    }
    // Fallback policy: every endpoint and page needs a signed-in user unless it is on the allow-list.
    o.ConfigureAdditionalPolicies = TutorAccess.ConfigurePolicies;
});
// Idempotent legacy Users.json (unsalted SHA256) -> AuthUser import (upgrade-on-login).
builder.Services.AddScoped<AuthUserImportService>();

// User storage service (JSON file-based per-user progress; username-keyed, kept as-is).
builder.Services.AddSingleton<UserStorageService>();

// News services
builder.Services.AddHttpClient<OpenNewsApiController>();
builder.Services.AddSingleton<INewsController>(sp =>
    sp.GetRequiredService<OpenNewsApiController>());
builder.Services.AddSingleton<NewsService>();

// Quiz services
builder.Services.AddSingleton<QuizGenerationService>();
builder.Services.AddSingleton<IQuizController, LocalQuizController>();
// Scoped (one instance per circuit): the in-progress session lives in mutable instance
// fields, so a singleton let two concurrently-quizzing users stomp each other's session
// (TUT-T152).
builder.Services.AddScoped<QuizService>();

// Course packaging lifecycle — identical registrations to Tutor.Cli so a bundle
// built/installed by one front door is indistinguishable to the other.
builder.Services.AddSingleton<CourseExporter>();
builder.Services.AddSingleton<BundleImporter>();
builder.Services.AddSingleton<CourseDeleteService>();
builder.Services.AddSingleton<InstalledCourseRegistry>();
builder.Services.AddSingleton<CourseBlobStore>();
builder.Services.AddSingleton<CourseInstallService>();
// Library page actions, authorized against the Admin policy on the server (per circuit user).
builder.Services.AddScoped<Tutor.Shared.Services.LibraryAdminActions>();
// Course authoring actions, authorized against the Author policy on the server (TUT-T59).
builder.Services.AddScoped<Tutor.Shared.Services.CourseAuthoringActions>();
// Users page actions, authorized against the Admin policy on the server (TUT-T146).
builder.Services.AddScoped<Tutor.Shared.Services.UserAdminActions>();

// Sign-in and bundle-download rate limits (TUT-T59); permits and windows are Vault settings.
builder.Services.AddTutorRateLimits(tutorSettings);

var app = builder.Build();

// Starts bridging Log.* calls into MindAttic.Log (constructor subscribes); resolved before the
// auth startup orchestration below so its own Log.* calls aren't lost from the persisted log.
_ = app.Services.GetRequiredService<MindAtticLogBridge>();

// --- Auth startup orchestration: migrate (dev) -> import legacy users -> seed bootstrap admin.
//     MigrateAsync is dev-only (prod DDL runs in CI under db_ddladmin). Import runs before Seed so
//     ryan/erin come in first (SeedAdminAsync no-ops once any user exists). ---
using (var scope = app.Services.CreateScope())
{
    var sp = scope.ServiceProvider;
    if (app.Environment.IsDevelopment())
        await sp.GetRequiredService<TutorAuthDbContext>().Database.MigrateAsync();
    var imported = await sp.GetRequiredService<AuthUserImportService>().ImportAsync();
    Console.WriteLine($"[auth] legacy user import: {imported} account(s) migrated.");
    await sp.GetRequiredService<MindAttic.Authentication.Services.AuthBootstrapper>().SeedAdminAsync();
}

var settings = app.Services.GetRequiredService<SettingsService>();
_ = settings.LoadLogSettingsAsync();

_ = BackgroundQueueService.InitializeAsync(app.Services);

// Installs the bundled courses named in Tutor's SeedBundledCourses setting, idempotently (TUT-T60).
BundledCourseSeeder.Start(app.Services, app.Environment.ContentRootPath);

// Honor the reverse proxy's forwarded scheme/IP (secure cookie + real client IP) before auth.
// Must run first: UseHttpsRedirection/UseHsts below read Request.Scheme, and behind a
// TLS-terminating proxy the unforwarded scheme is http, which redirect-loops every request.
var forwardedHeaders = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
};
forwardedHeaders.KnownIPNetworks.Clear();
forwardedHeaders.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeaders);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles();

// authn + authz + forced-step (MustChangePassword -> /account/change-password) + scoped CSP.
app.UseMindAtticAuthentication();
// After authentication so the bundle-download limit can partition by signed-in user.
app.UseRateLimiter();
app.UseAntiforgery();

// Default-deny (TUT-T52): components, the Blazor hub, auth endpoints, health checks and the bundle
// download, all behind the signed-in fallback policy except TutorAccess's explicit anonymous allow-list.
app.MapTutorEndpoints();

app.Run();
