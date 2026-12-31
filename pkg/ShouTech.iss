; ShouTech ERP - Inno Setup installer script.
; Build with pkg/build-installer.ps1 on Windows (Inno Setup 6).
; Company data lives per Windows user under %LOCALAPPDATA%\ShouTech
; with exactly Data and Backups (AppPaths), outside the install
; folder: upgrades replace program
; files only, and uninstall asks before touching company data.

#ifndef MyAppVersion
  #define MyAppVersion "10.6.0"
#endif
#define MyAppName "ShouTech ERP"
#define MyAppPublisher "ShouTech Software"
#define MyAppExeName "ShouTech.ERP.exe"
#define MyPublishDir "publish"

[Setup]
AppId={{7E3A9C41-5B2D-4F08-9A6E-2C1D8B47F530}
AppName={#MyAppName}
AppVerName={#MyAppName} {#MyAppVersion}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Setup
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}
DefaultDirName={autopf}\ShouTech ERP
DefaultGroupName={#MyAppName}
; Exact sequence (owner directive 2026-12-10): first the language
; window, then the scroll-gated EULA in that language, then the
; guided installation pages (welcome, requirements, folder,
; installation type/components, database guidance, Start-menu
; folder, shortcuts, ready summary), then the installation page
; with its progress bar and stage labels. The standard welcome
; page would sit between language and EULA, so it is disabled
; and replaced by a custom welcome page after the license page.
ShowLanguageDialog=yes
UsePreviousLanguage=yes
DisableWelcomePage=yes
DisableDirPage=no
DisableProgramGroupPage=no
DisableReadyPage=no
DisableFinishedPage=no
AllowNoIcons=yes
UsePreviousAppDir=yes
UsePreviousGroup=yes
UsePreviousTasks=yes
UsePreviousSetupType=yes
AlwaysShowDirOnReadyPage=yes
AlwaysShowGroupOnReadyPage=yes
ShowComponentSizes=yes
DirExistsWarning=auto
EnableDirDoesntExistWarning=yes
OutputDir=output
OutputBaseFilename=ShouTech-ERP-Setup-{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
; Modern Fluent-like identity (stage 17, Man 2026-12-30): native
; Inno 6.7+ dynamic style follows the Windows light/dark theme.
; Light = light blue-gray slate like the program; dark = the
; built-in multi-level dark slate with white text. True Mica is
; not available to an Inno wizard and is not faked. The build
; script refuses ISCC older than 6.7 so this cannot degrade.
WizardStyle=modern dynamic windows11 includetitlebar hidebevels
WizardBackColor=#EDF1F5
WizardBackColorDynamicDark=#16202B
WizardImageBackColor=#DCE6EF
WizardImageBackColorDynamicDark=#1E2C3A
WizardSmallImageBackColor=#EDF1F5
WizardSmallImageBackColorDynamicDark=#16202B
; The wizard can be enlarged; it uses standard Windows controls,
; follows the Windows text size, and mirrors right-to-left for
; Arabic, so keyboard navigation (Tab, Shift+Tab, Space, Enter)
; and assistive tools for Windows dialogs keep working.
WizardResizable=yes
MinVersion=10.0
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
CloseApplications=yes
CloseApplicationsFilter={#MyAppExeName},StSupp.exe,StFix.exe,StSrv.exe,StUpd.exe,StAct.exe
RestartApplications=no
AllowCancelDuringInstall=yes
ChangesAssociations=yes
ChangesEnvironment=no
Uninstallable=yes
CreateUninstallRegKey=yes
UninstallDisplayName={#MyAppName} {#MyAppVersion}
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupLogging=yes
; Only one Setup instance at a time: two concurrent setups replacing
; the same program files could leave a mixed, un-runnable install
; that neither rollback can repair.
SetupMutex=ShouTechERPSetupMutex
LicenseFile=EULA.txt
#ifdef SignSetup
SignTool=shoutechsign
SignedUninstaller=yes
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

; Custom wizard text in the four setup languages. %n is a line
; break (expanded by the code) and %1 is a value filled in by the
; code. Keep every key present in all four languages.
[CustomMessages]
english.EulaScrollHint=Scroll to the end of the agreement to enable the accept option.
english.WelcomeCaption=Welcome
english.WelcomeDesc=ShouTech ERP installation
english.WelcomeBody=This wizard installs ShouTech ERP %1 on your computer.%n%nIt guides you through the requirements, the program folder, the installation type, database guidance, shortcuts, and a final summary before anything is installed. Company data is stored separately from the program folder and is kept during upgrades and repairs. The language you chose at the start is recorded for the program, so it opens in that language.%n%nClick Next to continue, or Cancel to exit Setup.
english.LicenseLangNote=Agreement language: English first, Arabic follows in the same document.
english.TypeFull=Full installation (recommended)
english.TypeSqliteOnly=SQLite only (without the bundled PostgreSQL server)
english.CompCore=ShouTech ERP program files (required)
english.CompPgsql=Bundled PostgreSQL server (for PostgreSQL companies)
english.ReqCaption=Before you begin
english.ReqDesc=Requirements and preparation
english.ReqBody=This setup installs ShouTech ERP program files for all users of this computer. Company data is stored separately for each Windows user under %LOCALAPPDATA%\ShouTech (Data / Backups) and is not stored in the program folder.%n%nRequirements:%n- 64-bit Windows 10 or Windows 11.%n- Administrator rights on this computer.%n- Enough free disk space for the components shown later in this wizard.%n%nBefore you continue:%n- Close ShouTech ERP if it is running. Setup asks before closing it.%n- If you are upgrading or repairing, back up your company data first and keep the backup outside the program folder.%n- You can go back and change any choice until you click Install on the ready page.%n- The wizard can be enlarged. Use Tab and Shift+Tab to move between controls, Space to select, and Enter to continue. Arabic is shown right-to-left.
english.FreshInstall=No existing ShouTech ERP installation was detected on this computer. This is a new installation.
english.UpgradeDetected=An existing ShouTech ERP installation (version %1) was detected. Setup will reuse its folder and settings and replace the program files. Run it again with the same version to repair the program files. Company data outside the program folder is kept. Back up your company data before you continue.
english.DbCaption=Database guidance
english.DbDesc=Choose how company data will be stored
english.DbSub=SQLite is the default and needs no server or password. PostgreSQL is optional. This page does not create a company or a database and does not ask for any database password. You confirm the database when you create or open a company in ShouTech ERP.
english.DbSqlite=SQLite (default, recommended to get started)
english.DbPostgres=Bundled PostgreSQL (a ShouTech employee activates it and sets its password, never the customer)
english.DbExternal=Existing external PostgreSQL server (configured in the program with that server's existing password)
english.DbPostgresNeedsComponent=You chose the bundled PostgreSQL server, but that component is not selected. Go back and choose the full installation, or select the bundled PostgreSQL component, or choose SQLite on this page.
english.DbReadyPrefix=Database guidance:
english.ReadyExtra=Company data under %LOCALAPPDATA%\ShouTech (Data / Backups) is kept during installation, upgrade, and repair. Nothing is installed until you click Install. If an error occurs or you cancel, let Setup finish rolling back the program files, note the exact message, and keep the setup log from the Windows temporary folder. Then run this same setup again to repair, or give the message and the log to whoever supports your installation. Do not delete company data to fix an installation error.
english.VendorActivate=Activate bundled PostgreSQL (ShouTech employees only)
english.CompTools=Standalone tools (support, database repair, server info, update, activation)
english.ToolSupp=Contact support (StSupp)
english.ToolFix=Repair databases (StFix)
english.ToolSrv=Server information (StSrv)
english.ToolUpd=Repair / update program (StUpd)
english.ToolAct=Activate ShouTech ERP (StAct)
english.PathsCaption=Data and backup folders
english.PathsDesc=Where company data lives
english.PathsBody=Company data is stored separately for each Windows user, outside the program folder, so upgrades, repairs, and uninstalling the program keep it:%n%n- Databases: %LOCALAPPDATA%\ShouTech\Data\<Company>\<Company>.db%n- Backups: %LOCALAPPDATA%\ShouTech\Backups%n- Settings: %LOCALAPPDATA%\ShouTech\Data (opaque encrypted containers; only the company database and log.log are readable-named)%n%nThese folders are fixed by the program for each user and are created on first run; Setup (running as administrator) does not choose or move them. Keep your own tested backups also outside this computer. The activation/demo record declared in the license agreement is kept after uninstall so a reinstall cannot reset the demo.
english.PathsReadyPrefix=Data and backup folders (per Windows user, kept on upgrade/repair/uninstall):
english.UninstallDataKept=Only the ShouTech program, its tools, and its shortcuts will be removed.%n%nYour company databases, the company index, backups, and settings under %LOCALAPPDATA%\ShouTech (Data / Backups) always remain untouched, so reinstalling later uses the same companies again. Data is never deleted by uninstalling, even if the program itself had a fault.
english.BackupFileType=ShouTech backup file
english.PackageFileType=ShouTech encrypted file
english.InstallingSize=Installed %1 MB of %2 MB (%3%)
english.RunAfterInstall=Run ShouTech ERP now?
english.DowngradeRefused=ShouTech ERP %1 is already installed on this computer. This setup is the older version %2, and installing it over the newer version is refused: the newer version may have upgraded company databases that the older program cannot open. Nothing was changed. To go back, uninstall first, install the older version, and restore the company backup taken before the upgrade.
english.UninstallTaskRemoveFailed=The ShouTech device identity scheduled task could not be removed automatically. Remove the task "ShouTech Device Identity" from Windows Task Scheduler.
arabic.EulaScrollHint=مرّر إلى نهاية الاتفاقية لتفعيل خيار القبول.
arabic.WelcomeCaption=مرحبًا
arabic.WelcomeDesc=تثبيت ShouTech ERP
arabic.WelcomeBody=يثبّت هذا المعالج ShouTech ERP %1 على حاسوبك.%n%nويرشدك عبر المتطلبات ومجلد البرنامج ونوع التثبيت وإرشادات قاعدة البيانات والاختصارات وملخص أخير قبل تثبيت أي شيء. وتُحفظ بيانات الشركات منفصلة عن مجلد البرنامج وتبقى محفوظة أثناء الترقية والإصلاح. وتُسجَّل اللغة التي اخترتها في البداية للبرنامج، فيفتح بتلك اللغة.%n%nانقر «التالي» للمتابعة، أو «إلغاء» للخروج من المعالج.
arabic.LicenseLangNote=لغة الاتفاقية: العربية أولًا، ويليها النص الإنجليزي في المستند نفسه.
arabic.TypeFull=تثبيت كامل (موصى به)
arabic.TypeSqliteOnly=SQLite فقط (بدون خادم PostgreSQL المدمج)
arabic.CompCore=ملفات برنامج ShouTech ERP (مطلوبة)
arabic.CompPgsql=خادم PostgreSQL المدمج (لشركات PostgreSQL)
arabic.ReqCaption=قبل أن تبدأ
arabic.ReqDesc=المتطلبات والتحضير
arabic.ReqBody=يثبّت هذا المعالج ملفات برنامج ShouTech ERP لجميع مستخدمي هذا الحاسوب. وتُحفظ بيانات الشركات منفصلة لكل مستخدم Windows في %LOCALAPPDATA%\ShouTech (Data / Backups) ولا تُحفظ في مجلد البرنامج.%n%nالمتطلبات:%n- Windows 10 أو Windows 11 بنظام 64 بت.%n- صلاحيات المسؤول على هذا الحاسوب.%n- مساحة خالية كافية على القرص للمكوّنات التي ستظهر لاحقًا في هذا المعالج.%n%nقبل المتابعة:%n- أغلق ShouTech ERP إذا كان يعمل. وسيطلب المعالج الإذن قبل إغلاقه.%n- إذا كنت تقوم بالترقية أو الإصلاح، فانسخ بيانات شركاتك احتياطيًا أولًا واحتفظ بالنسخة خارج مجلد البرنامج.%n- يمكنك الرجوع وتغيير أي اختيار حتى تنقر «تثبيت» في صفحة الجاهزية.%n- يمكن تكبير نافذة المعالج. استخدم Tab وShift+Tab للتنقل بين العناصر، ومسافة للاختيار، وEnter للمتابعة. وتظهر العربية من اليمين إلى اليسار.
arabic.FreshInstall=لم يتم العثور على تثبيت سابق لبرنامج ShouTech ERP على هذا الحاسوب. هذا تثبيت جديد.
arabic.UpgradeDetected=تم العثور على تثبيت سابق لبرنامج ShouTech ERP (الإصدار %1). سيعيد المعالج استخدام مجلده وإعداداته ويستبدل ملفات البرنامج. وشغّل المعالج مرة أخرى بالإصدار نفسه لإصلاح ملفات البرنامج. وتبقى بيانات الشركات خارج مجلد البرنامج محفوظة. انسخ بيانات شركاتك احتياطيًا قبل المتابعة.
arabic.DbCaption=إرشادات قاعدة البيانات
arabic.DbDesc=اختر كيفية حفظ بيانات الشركات
arabic.DbSub=قاعدة SQLite هي الافتراضية ولا تحتاج إلى خادم أو كلمة مرور. أما PostgreSQL فهي اختيارية. ولا تنشئ هذه الصفحة شركة أو قاعدة بيانات ولا تطلب أي كلمة مرور لقاعدة البيانات. وستؤكد قاعدة البيانات عند إنشاء شركة أو فتحها في ShouTech ERP.
arabic.DbSqlite=SQLite (الافتراضية، وموصى بها للبدء)
arabic.DbPostgres=PostgreSQL المدمجة (يفعّلها موظف من ShouTech ويعيّن كلمة مرورها، ولا يفعل ذلك العميل أبدًا)
arabic.DbExternal=خادم PostgreSQL خارجي موجود (يُضبط في البرنامج بكلمة مرور ذلك الخادم الحالية)
arabic.DbPostgresNeedsComponent=اخترت خادم PostgreSQL المدمج، لكن هذا المكوّن غير محدد. ارجع واختر التثبيت الكامل، أو حدّد مكوّن PostgreSQL المدمج، أو اختر SQLite في هذه الصفحة.
arabic.DbReadyPrefix=إرشادات قاعدة البيانات:
arabic.ReadyExtra=تبقى بيانات الشركات في %LOCALAPPDATA%\ShouTech (Data / Backups) محفوظة أثناء التثبيت والترقية والإصلاح. ولا يُثبَّت أي شيء حتى تنقر «تثبيت». وإذا حدث خطأ أو ألغيت العملية، فدع المعالج ينهي التراجع عن ملفات البرنامج، ودوّن نص الرسالة بدقة، واحتفظ بسجل التثبيت من مجلد Windows المؤقت. ثم شغّل هذا المعالج نفسه مرة أخرى للإصلاح، أو أعطِ الرسالة والسجل لمن يدعم تثبيتك. ولا تحذف بيانات الشركات لإصلاح خطأ في التثبيت.
arabic.VendorActivate=تفعيل PostgreSQL المدمجة (لموظفي ShouTech فقط)
arabic.CompTools=الأدوات المستقلة (تواصل، إصلاح قواعد، معلومات سيرفر، تحديث، تفعيل)
arabic.ToolSupp=التواصل مع الدعم (StSupp)
arabic.ToolFix=إصلاح قواعد البيانات (StFix)
arabic.ToolSrv=معلومات السيرفر (StSrv)
arabic.ToolUpd=إصلاح / تحديث البرنامج (StUpd)
arabic.ToolAct=تفعيل ShouTech ERP ‏(StAct)
arabic.PathsCaption=مجلدات البيانات والنسخ الاحتياطي
arabic.PathsDesc=أين تحفظ بيانات الشركات
arabic.PathsBody=تحفظ بيانات الشركات منفصلة لكل مستخدم Windows خارج مجلد البرنامج، فتبقى محفوظة عند الترقية والإصلاح وإلغاء تثبيت البرنامج:%n%n- قواعد البيانات: %LOCALAPPDATA%\ShouTech\Data\<Company>\<Company>.db%n- النسخ الاحتياطية: %LOCALAPPDATA%\ShouTech\Backups%n- الإعدادات: %LOCALAPPDATA%\ShouTech\Data (حاويات مشفرة مبهمة؛ قاعدة بيانات الشركة وlog.log فقط بأسماء مقروءة)%n%nهذه المجلدات ثابتة في البرنامج لكل مستخدم وتنشأ عند أول تشغيل؛ ولا يختارها المثبت (العامل بصلاحيات المسؤول) ولا ينقلها. واحتفظ بنسخك الاحتياطية المختبرة خارج هذا الحاسوب أيضًا. ويبقى سجل التفعيل/الديمو المعلن في اتفاقية الترخيص بعد إلغاء التثبيت حتى لا تصفر إعادة التنصيب الديمو.
arabic.PathsReadyPrefix=مجلدات البيانات والنسخ الاحتياطي (لكل مستخدم Windows، تبقى عند الترقية/الإصلاح/الإزالة):
arabic.UninstallDataKept=ستُزال فقط ملفات برنامج ShouTech وأدواته واختصاراته.%n%nوتبقى قواعد بيانات شركاتك وفهرس الشركات والنسخ الاحتياطية والإعدادات في %LOCALAPPDATA%\ShouTech (Data / Backups) محفوظة دائمًا دون مساس، فتستخدم إعادة التثبيت لاحقًا الشركات نفسها. ولا تُحذف البيانات أبدًا بإلغاء التثبيت، حتى لو كان العطل في البرنامج نفسه.
arabic.BackupFileType=ملف نسخة احتياطية ShouTech
arabic.PackageFileType=ملف ShouTech المشفر
arabic.InstallingSize=نُصّب %1 ميغابايت من %2 ميغابايت (%3٪)
arabic.RunAfterInstall=تشغيل ShouTech ERP الآن؟
arabic.DowngradeRefused=ShouTech ERP %1 مثبّت بالفعل على هذا الحاسوب. هذا المثبّت هو الإصدار الأقدم %2، وتثبيته فوق الإصدار الأحدث مرفوض: فقد يكون الإصدار الأحدث قد رقّى قواعد بيانات الشركات بحيث لا يستطيع البرنامج الأقدم فتحها. لم يتغيّر شيء. للعودة إلى الإصدار الأقدم: ألغِ التثبيت أولًا، ثم ثبّت الإصدار الأقدم، واستعد نسخة الشركات الاحتياطية المأخوذة قبل الترقية.
arabic.UninstallTaskRemoveFailed=تعذّرت إزالة مهمة هوية جهاز ShouTech المجدولة تلقائيًا. أزل المهمة "ShouTech Device Identity" من مجدول مهام Windows.
french.EulaScrollHint=Faites défiler jusqu'à la fin du contrat pour activer l'option d'acceptation.
french.WelcomeCaption=Bienvenue
french.WelcomeDesc=Installation de ShouTech ERP
french.WelcomeBody=Cet assistant installe ShouTech ERP %1 sur votre ordinateur.%n%nIl vous guide à travers la configuration requise, le dossier du programme, le type d'installation, les conseils sur la base de données, les raccourcis et un récapitulatif final avant toute installation. Les données des sociétés sont stockées séparément du dossier du programme et sont conservées lors des mises à niveau et des réparations. La langue choisie au début est enregistrée pour le programme, qui s'ouvrira dans cette langue.%n%nCliquez sur Suivant pour continuer, ou sur Annuler pour quitter l'assistant.
french.LicenseLangNote=Langue du contrat : anglais d'abord, texte arabe à la suite dans le même document, faute de version française approuvée.
french.TypeFull=Installation complète (recommandée)
french.TypeSqliteOnly=SQLite uniquement (sans le serveur PostgreSQL intégré)
french.CompCore=Fichiers du programme ShouTech ERP (obligatoires)
french.CompPgsql=Serveur PostgreSQL intégré (pour les sociétés PostgreSQL)
french.ReqCaption=Avant de commencer
french.ReqDesc=Configuration requise et préparation
french.ReqBody=Cet assistant installe les fichiers du programme ShouTech ERP pour tous les utilisateurs de cet ordinateur. Les données des sociétés sont stockées séparément pour chaque utilisateur Windows dans %LOCALAPPDATA%\ShouTech (Data / Backups) et non dans le dossier du programme.%n%nConfiguration requise :%n- Windows 10 ou Windows 11 en 64 bits.%n- Droits d'administrateur sur cet ordinateur.%n- Suffisamment d'espace disque libre pour les composants affichés plus loin dans cet assistant.%n%nAvant de continuer :%n- Fermez ShouTech ERP s'il est en cours d'exécution. L'assistant demandera avant de le fermer.%n- En cas de mise à niveau ou de réparation, sauvegardez d'abord les données de vos sociétés et conservez la sauvegarde hors du dossier du programme.%n- Vous pouvez revenir en arrière et modifier chaque choix jusqu'au clic sur Installer dans la page de confirmation.%n- La fenêtre de l'assistant peut être agrandie. Utilisez Tab et Maj+Tab pour passer d'un contrôle à l'autre, Espace pour sélectionner et Entrée pour continuer. L'arabe s'affiche de droite à gauche.
french.FreshInstall=Aucune installation existante de ShouTech ERP n'a été détectée sur cet ordinateur. Il s'agit d'une nouvelle installation.
french.UpgradeDetected=Une installation existante de ShouTech ERP (version %1) a été détectée. L'assistant réutilisera son dossier et ses paramètres et remplacera les fichiers du programme. Relancez-le avec la même version pour réparer les fichiers du programme. Les données des sociétés situées hors du dossier du programme sont conservées. Sauvegardez les données de vos sociétés avant de continuer.
french.DbCaption=Conseils sur la base de données
french.DbDesc=Choisissez comment les données des sociétés seront stockées
french.DbSub=SQLite est le choix par défaut et ne demande ni serveur ni mot de passe. PostgreSQL est facultatif. Cette page ne crée ni société ni base de données et ne demande aucun mot de passe de base de données. Vous confirmerez la base de données lors de la création ou de l'ouverture d'une société dans ShouTech ERP.
french.DbSqlite=SQLite (par défaut, recommandé pour commencer)
french.DbPostgres=PostgreSQL intégré (un employé ShouTech l'active et définit son mot de passe, jamais le client)
french.DbExternal=Serveur PostgreSQL externe existant (configuré dans le programme avec le mot de passe actuel de ce serveur)
french.DbPostgresNeedsComponent=Vous avez choisi le serveur PostgreSQL intégré, mais ce composant n'est pas sélectionné. Revenez en arrière et choisissez l'installation complète, sélectionnez le composant PostgreSQL intégré, ou choisissez SQLite sur cette page.
french.DbReadyPrefix=Conseils sur la base de données :
french.ReadyExtra=Les données des sociétés dans %LOCALAPPDATA%\ShouTech (Data / Backups) sont conservées pendant l'installation, la mise à niveau et la réparation. Rien n'est installé avant le clic sur Installer. En cas d'erreur ou d'annulation, laissez l'assistant terminer l'annulation des fichiers du programme, notez le message exact et conservez le journal d'installation du dossier temporaire de Windows. Relancez ensuite ce même assistant pour réparer, ou transmettez le message et le journal à la personne qui assure le support de votre installation. Ne supprimez pas les données des sociétés pour corriger une erreur d'installation.
french.VendorActivate=Activer PostgreSQL intégré (employés ShouTech uniquement)
french.CompTools=Outils autonomes (support, réparation des bases, infos serveur, mise à jour, activation)
french.ToolSupp=Contacter le support (StSupp)
french.ToolFix=Réparer les bases de données (StFix)
french.ToolSrv=Informations serveur (StSrv)
french.ToolUpd=Réparer / mettre à jour le programme (StUpd)
french.ToolAct=Activer ShouTech ERP (StAct)
french.PathsCaption=Dossiers de données et de sauvegarde
french.PathsDesc=Où vivent les données des sociétés
french.PathsBody=Les données des sociétés sont stockées séparément pour chaque utilisateur Windows, hors du dossier du programme, et sont conservées lors des mises à niveau, réparations et de la désinstallation :%n%n- Bases de données : %LOCALAPPDATA%\ShouTech\Data\<Company>\<Company>.db%n- Sauvegardes : %LOCALAPPDATA%\ShouTech\Backups%n- Paramètres : %LOCALAPPDATA%\ShouTech\Data (conteneurs chiffrés opaques ; seuls la base de la société et log.log ont des noms lisibles)%n%nCes dossiers sont fixes dans le programme pour chaque utilisateur et créés au premier lancement ; l'assistant (en administrateur) ne les choisit ni ne les déplace. Conservez aussi vos sauvegardes testées hors de cet ordinateur. L'enregistrement d'activation/démo déclaré dans le contrat est conservé après désinstallation afin qu'une réinstallation ne remette pas la démo à zéro.
french.PathsReadyPrefix=Dossiers de données et de sauvegarde (par utilisateur Windows, conservés) :
french.UninstallDataKept=Seuls le programme ShouTech, ses outils et ses raccourcis seront supprimés.%n%nVos bases de données de sociétés, l'index des sociétés, les sauvegardes et les paramètres dans %LOCALAPPDATA%\ShouTech (Data / Backups) restent toujours intacts : une réinstallation ultérieure réutilisera les mêmes sociétés. La désinstallation ne supprime jamais les données, même si le programme lui-même était en panne.
french.BackupFileType=Fichier de sauvegarde ShouTech
french.PackageFileType=Fichier chiffré ShouTech
french.InstallingSize=%1 Mo installés sur %2 Mo (%3 %)
french.RunAfterInstall=Lancer ShouTech ERP maintenant ?
french.DowngradeRefused=ShouTech ERP %1 est déjà installé sur cet ordinateur. Ce programme d'installation est l'ancienne version %2, et son installation par-dessus la version plus récente est refusée : la version plus récente a pu mettre à niveau des bases de données de sociétés que l'ancien programme ne peut pas ouvrir. Rien n'a été modifié. Pour revenir en arrière, désinstallez d'abord, installez l'ancienne version, puis restaurez la sauvegarde des sociétés prise avant la mise à niveau.
french.UninstallTaskRemoveFailed=La tâche planifiée d'identité de l'appareil ShouTech n'a pas pu être supprimée automatiquement. Supprimez la tâche "ShouTech Device Identity" dans le Planificateur de tâches de Windows.
turkish.EulaScrollHint=Kabul seçeneğini etkinleştirmek için sözleşmenin sonuna kaydırın.
turkish.WelcomeCaption=Hoş geldiniz
turkish.WelcomeDesc=ShouTech ERP kurulumu
turkish.WelcomeBody=Bu sihirbaz ShouTech ERP %1 programını bilgisayarınıza kurar.%n%nHerhangi bir şey kurulmadan önce gereksinimler, program klasörü, kurulum türü, veritabanı bilgisi, kısayollar ve son özet boyunca size yol gösterir. Şirket verileri program klasöründen ayrı saklanır ve yükseltme ile onarım sırasında korunur. Başta seçtiğiniz dil program için kaydedilir, program o dilde açılır.%n%nDevam etmek için İleri, sihirbazdan çıkmak için İptal düğmesine tıklayın.
turkish.LicenseLangNote=Sözleşme dili: önce İngilizce, Arapça metin aynı belgede ardından gelir, onaylanmış Türkçe sürüm henüz yoktur.
turkish.TypeFull=Tam kurulum (önerilen)
turkish.TypeSqliteOnly=Yalnızca SQLite (yerleşik PostgreSQL sunucusu olmadan)
turkish.CompCore=ShouTech ERP program dosyaları (zorunlu)
turkish.CompPgsql=Yerleşik PostgreSQL sunucusu (PostgreSQL şirketleri için)
turkish.ReqCaption=Başlamadan önce
turkish.ReqDesc=Gereksinimler ve hazırlık
turkish.ReqBody=Bu sihirbaz, ShouTech ERP program dosyalarını bu bilgisayarın tüm kullanıcıları için kurar. Şirket verileri her Windows kullanıcısı için %LOCALAPPDATA%\ShouTech (Data / Backups) altında ayrı saklanır ve program klasöründe saklanmaz.%n%nGereksinimler:%n- 64 bit Windows 10 veya Windows 11.%n- Bu bilgisayarda yönetici hakları.%n- Bu sihirbazda daha sonra gösterilen bileşenler için yeterli boş disk alanı.%n%nDevam etmeden önce:%n- Çalışıyorsa ShouTech ERP programını kapatın. Sihirbaz kapatmadan önce sorar.%n- Yükseltme veya onarım yapıyorsanız önce şirket verilerinizi yedekleyin ve yedeği program klasörünün dışında saklayın.%n- Hazır sayfasında Kur düğmesine tıklayana kadar geri dönüp her seçimi değiştirebilirsiniz.%n- Sihirbaz penceresi büyütülebilir. Denetimler arasında Tab ve Shift+Tab, seçim için Boşluk ve devam etmek için Enter kullanın. Arapça sağdan sola gösterilir.
turkish.FreshInstall=Bu bilgisayarda mevcut bir ShouTech ERP kurulumu bulunamadı. Bu yeni bir kurulumdur.
turkish.UpgradeDetected=Mevcut bir ShouTech ERP kurulumu (sürüm %1) bulundu. Sihirbaz klasörünü ve ayarlarını yeniden kullanacak ve program dosyalarını değiştirecektir. Program dosyalarını onarmak için sihirbazı aynı sürümle yeniden çalıştırın. Program klasörünün dışındaki şirket verileri korunur. Devam etmeden önce şirket verilerinizi yedekleyin.
turkish.DbCaption=Veritabanı bilgisi
turkish.DbDesc=Şirket verilerinin nasıl saklanacağını seçin
turkish.DbSub=SQLite varsayılandır ve sunucu ya da parola gerektirmez. PostgreSQL isteğe bağlıdır. Bu sayfa şirket veya veritabanı oluşturmaz ve hiçbir veritabanı parolası istemez. Veritabanını, ShouTech ERP içinde şirket oluştururken veya açarken onaylarsınız.
turkish.DbSqlite=SQLite (varsayılan, başlamak için önerilir)
turkish.DbPostgres=Yerleşik PostgreSQL (bir ShouTech çalışanı etkinleştirir ve parolasını belirler, müşteri asla belirlemez)
turkish.DbExternal=Mevcut harici PostgreSQL sunucusu (programda o sunucunun mevcut parolasıyla ayarlanır)
turkish.DbPostgresNeedsComponent=Yerleşik PostgreSQL sunucusunu seçtiniz ancak bu bileşen seçili değil. Geri dönüp tam kurulumu seçin, yerleşik PostgreSQL bileşenini seçin veya bu sayfada SQLite seçin.
turkish.DbReadyPrefix=Veritabanı bilgisi:
turkish.ReadyExtra=%LOCALAPPDATA%\ShouTech (Data / Backups) altındaki şirket verileri kurulum, yükseltme ve onarım sırasında korunur. Kur düğmesine tıklayana kadar hiçbir şey kurulmaz. Bir hata oluşursa veya iptal ederseniz sihirbazın program dosyalarını geri almayı bitirmesine izin verin, iletinin tam metnini not edin ve Windows geçici klasöründeki kurulum günlüğünü saklayın. Ardından onarmak için aynı sihirbazı yeniden çalıştırın veya iletiyi ve günlüğü kurulumunuza destek veren kişiye iletin. Kurulum hatasını düzeltmek için şirket verilerini silmeyin.
turkish.VendorActivate=Yerleşik PostgreSQL sunucusunu etkinleştir (yalnızca ShouTech çalışanları)
turkish.CompTools=Bağımsız araçlar (destek, veritabanı onarımı, sunucu bilgisi, güncelleme, etkinleştirme)
turkish.ToolSupp=Destekle iletişim (StSupp)
turkish.ToolFix=Veritabanlarını onar (StFix)
turkish.ToolSrv=Sunucu bilgileri (StSrv)
turkish.ToolUpd=Programı onar / güncelle (StUpd)
turkish.ToolAct=ShouTech ERP etkinleştir (StAct)
turkish.PathsCaption=Veri ve yedek klasörleri
turkish.PathsDesc=Şirket verilerinin yeri
turkish.PathsBody=Şirket verileri her Windows kullanıcısı için program klasörünün dışında ayrı saklanır; yükseltme, onarım ve kaldırma sırasında korunur:%n%n- Veritabanları: %LOCALAPPDATA%\ShouTech\Data\<Company>\<Company>.db%n- Yedekler: %LOCALAPPDATA%\ShouTech\Backups%n- Ayarlar: %LOCALAPPDATA%\ShouTech\Data (opak şifreli kapsayıcılar; yalnızca şirket veritabanı ve log.log okunabilir adlıdır)%n%nBu klasörler programda her kullanıcı için sabittir ve ilk çalıştırmada oluşturulur; kurulum (yönetici olarak) bunları seçmez veya taşımaz. Test edilmiş yedeklerinizi bu bilgisayarın dışında da saklayın. Lisans sözleşmesinde açıklanan etkinleştirme/demo kaydı, yeniden kurulumun demoyu sıfırlamaması için kaldırma sonrasında korunur.
turkish.PathsReadyPrefix=Veri ve yedek klasörleri (kullanıcı başına, korunur):
turkish.UninstallDataKept=Yalnızca ShouTech programı, araçları ve kısayolları kaldırılacaktır.%n%nŞirket veritabanlarınız, şirket dizini, yedekler ve ayarlar %LOCALAPPDATA%\ShouTech (Data / Backups) altında her zaman dokunulmadan kalır; sonraki bir kurulum aynı şirketleri yeniden kullanır. Kaldırma işlemi verileri asla silmez, arıza programın kendisinde olsa bile.
turkish.BackupFileType=ShouTech yedek dosyası
turkish.PackageFileType=ShouTech şifreli dosyası
turkish.InstallingSize=%2 MB içinden %1 MB kuruldu (%3%)
turkish.RunAfterInstall=ShouTech ERP şimdi çalıştırılsın mı?
turkish.DowngradeRefused=ShouTech ERP %1 bu bilgisayarda zaten kurulu. Bu kurulum daha eski %2 sürümüdür ve daha yeni sürümün üzerine kurulması reddedilir: daha yeni sürüm, eski programın açamayacağı şirket veritabanlarını yükseltmiş olabilir. Hiçbir şey değişmedi. Geri dönmek için önce kaldırın, eski sürümü kurun ve yükseltmeden önce alınan şirket yedeğini geri yükleyin.
turkish.UninstallTaskRemoveFailed=ShouTech cihaz kimliği zamanlanmış görevi otomatik olarak kaldırılamadı. "ShouTech Device Identity" görevini Windows Görev Zamanlayıcısı içinden kaldırın.

; Standard wizard pages, worded for this product. [name] and
; [name/ver] are filled in by Setup and %n is a line break.
[Messages]
english.LicenseLabel3=Please read the following license agreement. It is shown in English first, with the Arabic text after it in the same document. Scroll to the end of the agreement to enable the accept option. You must accept the agreement to continue.
english.SelectDirLabel3=Setup will install [name] program files into the following folder. Keep the suggested folder unless your administrator directs otherwise. Company data is not stored in this folder.
english.SelectComponentsLabel2=Choose the installation type and components. The full installation is recommended. Choose SQLite only if no company on this computer will use the bundled PostgreSQL server. You can run Setup again later to add it.
english.SelectProgramGroupLabel2=Setup will create the program's shortcuts in the following Start menu folder. Keep the suggested name, or select "Don't create a Start menu folder" if you do not want Start menu shortcuts.
english.SelectTasksLabel2=Select the additional shortcuts you want. Shortcuts are optional and can be created or removed later in Windows. The desktop shortcut is not selected by default.
english.ReadyLabel1=Setup is ready to install [name] on your computer. Review every choice below. Click Back to change a choice, or Install to begin.
english.PreparingLabel=Setup is preparing to install [name] on your computer. If ShouTech ERP is running, save your work and close it when Setup asks.
english.InstallingLabel=Please wait while Setup installs [name] on your computer. Do not switch off the computer. If an error appears, note its exact text and let Setup finish before trying again.
english.FinishedLabel=Setup has finished installing [name] on your computer.%n%nQuick start: launch ShouTech ERP, choose your language and company, and sign in. To create a company, follow the setup wizard in the program and confirm the database there. SQLite is the default. Bundled PostgreSQL must first be activated by a ShouTech employee. Company data from an earlier installation is kept and opens as before.
english.FinishedLabelNoIcons=Setup has finished installing [name] on your computer.%n%nQuick start: launch ShouTech ERP from its program folder, choose your language and company, and sign in. To create a company, follow the setup wizard in the program and confirm the database there. SQLite is the default. Bundled PostgreSQL must first be activated by a ShouTech employee. Company data from an earlier installation is kept and opens as before.
arabic.LicenseLabel3=يرجى قراءة اتفاقية الترخيص التالية. تظهر بالعربية أولًا، ويليها النص الإنجليزي في المستند نفسه. مرّر إلى نهاية الاتفاقية لتفعيل خيار القبول. ويجب قبول الاتفاقية للمتابعة.
arabic.SelectDirLabel3=سيثبّت المعالج ملفات برنامج [name] في المجلد التالي. احتفظ بالمجلد المقترح ما لم يوجّهك المسؤول إلى غير ذلك. ولا تُحفظ بيانات الشركات في هذا المجلد.
arabic.SelectComponentsLabel2=اختر نوع التثبيت والمكوّنات. التثبيت الكامل موصى به. واختر SQLite فقط إذا لن تستخدم أي شركة على هذا الحاسوب خادم PostgreSQL المدمج. ويمكنك تشغيل المعالج مرة أخرى لاحقًا لإضافته.
arabic.SelectProgramGroupLabel2=سينشئ المعالج اختصارات البرنامج في مجلد قائمة «ابدأ» التالي. احتفظ بالاسم المقترح، أو حدّد خيار عدم إنشاء مجلد في قائمة «ابدأ» إذا لم ترد اختصارات فيها.
arabic.SelectTasksLabel2=حدّد الاختصارات الإضافية التي تريدها. الاختصارات اختيارية ويمكن إنشاؤها أو إزالتها لاحقًا في Windows. واختصار سطح المكتب غير محدد افتراضيًا.
arabic.ReadyLabel1=المعالج جاهز لتثبيت [name] على حاسوبك. راجع كل اختيار أدناه. وانقر «رجوع» لتغيير أي اختيار، أو «تثبيت» للبدء.
arabic.PreparingLabel=يستعد المعالج لتثبيت [name] على حاسوبك. إذا كان ShouTech ERP يعمل، فاحفظ عملك وأغلقه عندما يطلب المعالج ذلك.
arabic.InstallingLabel=يرجى الانتظار بينما يثبّت المعالج [name] على حاسوبك. ولا تطفئ الحاسوب. وإذا ظهر خطأ، فدوّن نصه بدقة ودع المعالج ينهي عمله قبل المحاولة مرة أخرى.
arabic.FinishedLabel=أنهى المعالج تثبيت [name] على حاسوبك.%n%nبدء سريع: شغّل ShouTech ERP، واختر لغتك وشركتك، وسجّل الدخول. ولإنشاء شركة، اتبع معالج الإعداد في البرنامج وأكّد قاعدة البيانات هناك. وقاعدة SQLite هي الافتراضية. ويجب أن يفعّل موظف من ShouTech قاعدة PostgreSQL المدمجة أولًا. وتبقى بيانات الشركات من تثبيت سابق محفوظة وتفتح كما كانت.
arabic.FinishedLabelNoIcons=أنهى المعالج تثبيت [name] على حاسوبك.%n%nبدء سريع: شغّل ShouTech ERP من مجلد برنامجه، واختر لغتك وشركتك، وسجّل الدخول. ولإنشاء شركة، اتبع معالج الإعداد في البرنامج وأكّد قاعدة البيانات هناك. وقاعدة SQLite هي الافتراضية. ويجب أن يفعّل موظف من ShouTech قاعدة PostgreSQL المدمجة أولًا. وتبقى بيانات الشركات من تثبيت سابق محفوظة وتفتح كما كانت.
french.LicenseLabel3=Veuillez lire le contrat de licence suivant. Il n'existe pas encore de version française approuvée du contrat, il est donc présenté en anglais, avec le texte arabe à la suite dans le même document. Faites défiler jusqu'à la fin du contrat pour activer l'option d'acceptation. Vous devez accepter le contrat pour continuer.
french.SelectDirLabel3=L'assistant installera les fichiers du programme [name] dans le dossier suivant. Conservez le dossier proposé sauf indication contraire de votre administrateur. Les données des sociétés ne sont pas stockées dans ce dossier.
french.SelectComponentsLabel2=Choisissez le type d'installation et les composants. L'installation complète est recommandée. Choisissez SQLite uniquement si aucune société de cet ordinateur n'utilisera le serveur PostgreSQL intégré. Vous pourrez relancer l'assistant plus tard pour l'ajouter.
french.SelectProgramGroupLabel2=L'assistant créera les raccourcis du programme dans le dossier du menu Démarrer suivant. Conservez le nom proposé, ou sélectionnez l'option de ne pas créer de dossier dans le menu Démarrer si vous ne voulez pas de raccourcis dans ce menu.
french.SelectTasksLabel2=Sélectionnez les raccourcis supplémentaires souhaités. Les raccourcis sont facultatifs et peuvent être créés ou supprimés plus tard dans Windows. Le raccourci sur le Bureau n'est pas sélectionné par défaut.
french.ReadyLabel1=L'assistant est prêt à installer [name] sur votre ordinateur. Vérifiez chaque choix ci-dessous. Cliquez sur Précédent pour modifier un choix, ou sur Installer pour commencer.
french.PreparingLabel=L'assistant se prépare à installer [name] sur votre ordinateur. Si ShouTech ERP est en cours d'exécution, enregistrez votre travail et fermez-le lorsque l'assistant le demande.
french.InstallingLabel=Veuillez patienter pendant l'installation de [name] sur votre ordinateur. N'éteignez pas l'ordinateur. Si une erreur apparaît, notez son texte exact et laissez l'assistant terminer avant de réessayer.
french.FinishedLabel=L'assistant a terminé l'installation de [name] sur votre ordinateur.%n%nDémarrage rapide : lancez ShouTech ERP, choisissez votre langue et votre société, puis connectez-vous. Pour créer une société, suivez l'assistant de configuration du programme et confirmez-y la base de données. SQLite est le choix par défaut. PostgreSQL intégré doit d'abord être activé par un employé ShouTech. Les données des sociétés d'une installation antérieure sont conservées et s'ouvrent comme avant.
french.FinishedLabelNoIcons=L'assistant a terminé l'installation de [name] sur votre ordinateur.%n%nDémarrage rapide : lancez ShouTech ERP depuis son dossier de programme, choisissez votre langue et votre société, puis connectez-vous. Pour créer une société, suivez l'assistant de configuration du programme et confirmez-y la base de données. SQLite est le choix par défaut. PostgreSQL intégré doit d'abord être activé par un employé ShouTech. Les données des sociétés d'une installation antérieure sont conservées et s'ouvrent comme avant.
turkish.LicenseLabel3=Lütfen aşağıdaki lisans sözleşmesini okuyun. Sözleşmenin onaylanmış bir Türkçe sürümü henüz bulunmadığından sözleşme İngilizce sunulur ve Arapça metin aynı belgede ardından gelir. Kabul seçeneğini etkinleştirmek için sözleşmenin sonuna kaydırın. Devam etmek için sözleşmeyi kabul etmelisiniz.
turkish.SelectDirLabel3=Sihirbaz, [name] program dosyalarını aşağıdaki klasöre kuracaktır. Yöneticiniz başka türlü söylemedikçe önerilen klasörü koruyun. Şirket verileri bu klasörde saklanmaz.
turkish.SelectComponentsLabel2=Kurulum türünü ve bileşenleri seçin. Tam kurulum önerilir. Bu bilgisayardaki hiçbir şirket yerleşik PostgreSQL sunucusunu kullanmayacaksa yalnızca SQLite seçeneğini seçin. Daha sonra eklemek için sihirbazı yeniden çalıştırabilirsiniz.
turkish.SelectProgramGroupLabel2=Sihirbaz, program kısayollarını aşağıdaki Başlat menüsü klasöründe oluşturacaktır. Önerilen adı koruyun veya Başlat menüsü kısayolu istemiyorsanız Başlat menüsü klasörü oluşturmama seçeneğini seçin.
turkish.SelectTasksLabel2=İstediğiniz ek kısayolları seçin. Kısayollar isteğe bağlıdır ve daha sonra Windows içinde oluşturulabilir veya kaldırılabilir. Masaüstü kısayolu varsayılan olarak seçili değildir.
turkish.ReadyLabel1=Sihirbaz [name] programını bilgisayarınıza kurmaya hazır. Aşağıdaki her seçimi gözden geçirin. Seçimi değiştirmek için Geri, başlamak için Kur düğmesine tıklayın.
turkish.PreparingLabel=Sihirbaz [name] programını bilgisayarınıza kurmaya hazırlanıyor. ShouTech ERP çalışıyorsa çalışmanızı kaydedin ve sihirbaz istediğinde programı kapatın.
turkish.InstallingLabel=Sihirbaz [name] programını bilgisayarınıza kurarken lütfen bekleyin. Bilgisayarı kapatmayın. Bir hata görünürse tam metnini not edin ve yeniden denemeden önce sihirbazın bitirmesine izin verin.
turkish.FinishedLabel=Sihirbaz [name] programını bilgisayarınıza kurmayı bitirdi.%n%nHızlı başlangıç: ShouTech ERP programını başlatın, dilinizi ve şirketinizi seçin ve oturum açın. Şirket oluşturmak için programdaki kurulum sihirbazını izleyin ve veritabanını orada onaylayın. SQLite varsayılandır. Yerleşik PostgreSQL önce bir ShouTech çalışanı tarafından etkinleştirilmelidir. Önceki kurulumdaki şirket verileri korunur ve eskisi gibi açılır.
turkish.FinishedLabelNoIcons=Sihirbaz [name] programını bilgisayarınıza kurmayı bitirdi.%n%nHızlı başlangıç: ShouTech ERP programını program klasöründen başlatın, dilinizi ve şirketinizi seçin ve oturum açın. Şirket oluşturmak için programdaki kurulum sihirbazını izleyin ve veritabanını orada onaylayın. SQLite varsayılandır. Yerleşik PostgreSQL önce bir ShouTech çalışanı tarafından etkinleştirilmelidir. Önceki kurulumdaki şirket verileri korunur ve eskisi gibi açılır.


; Real installation stages: Setup shows each label while that
; stage runs, next to the progress bar and the current file name.
english.StatusCreateDirs=Stage: creating program folders...
english.StatusExtractFiles=Stage: installing program files...
english.StatusCreateIcons=Stage: creating shortcuts...
english.StatusCreateIniEntries=Stage: saving installation settings...
english.StatusCreateRegistryEntries=Stage: registering the program with Windows...
english.StatusSavingUninstall=Stage: saving uninstall information...
english.StatusRunProgram=Stage: finishing installation...
english.StatusRestartingApplications=Stage: restarting applications...
english.StatusRollback=Rolling back the program files. Company data is not touched...
arabic.StatusCreateDirs=المرحلة: إنشاء مجلدات البرنامج...
arabic.StatusExtractFiles=المرحلة: تثبيت ملفات البرنامج...
arabic.StatusCreateIcons=المرحلة: إنشاء الاختصارات...
arabic.StatusCreateIniEntries=المرحلة: حفظ إعدادات التثبيت...
arabic.StatusCreateRegistryEntries=المرحلة: تسجيل البرنامج في Windows...
arabic.StatusSavingUninstall=المرحلة: حفظ معلومات إلغاء التثبيت...
arabic.StatusRunProgram=المرحلة: إنهاء التثبيت...
arabic.StatusRestartingApplications=المرحلة: إعادة تشغيل التطبيقات...
arabic.StatusRollback=التراجع عن ملفات البرنامج. لا تُمسّ بيانات الشركات...
french.StatusCreateDirs=Étape : création des dossiers du programme...
french.StatusExtractFiles=Étape : installation des fichiers du programme...
french.StatusCreateIcons=Étape : création des raccourcis...
french.StatusCreateIniEntries=Étape : enregistrement des paramètres d'installation...
french.StatusCreateRegistryEntries=Étape : enregistrement du programme dans Windows...
french.StatusSavingUninstall=Étape : enregistrement des informations de désinstallation...
french.StatusRunProgram=Étape : fin de l'installation...
french.StatusRestartingApplications=Étape : redémarrage des applications...
french.StatusRollback=Annulation des fichiers du programme. Les données des sociétés ne sont pas touchées...
turkish.StatusCreateDirs=Aşama: program klasörleri oluşturuluyor...
turkish.StatusExtractFiles=Aşama: program dosyaları kuruluyor...
turkish.StatusCreateIcons=Aşama: kısayollar oluşturuluyor...
turkish.StatusCreateIniEntries=Aşama: kurulum ayarları kaydediliyor...
turkish.StatusCreateRegistryEntries=Aşama: program Windows sistemine kaydediliyor...
turkish.StatusSavingUninstall=Aşama: kaldırma bilgileri kaydediliyor...
turkish.StatusRunProgram=Aşama: kurulum bitiriliyor...
turkish.StatusRestartingApplications=Aşama: uygulamalar yeniden başlatılıyor...
turkish.StatusRollback=Program dosyaları geri alınıyor. Şirket verilerine dokunulmaz...

; Full is the default type and the only one that installs the
; bundled PostgreSQL server. SQLite-only is an explicit opt-out
; for computers that will never open a PostgreSQL company.
; Re-running Setup and choosing Full adds the server later.
[Types]
Name: "full"; Description: "{cm:TypeFull}"
Name: "sqliteonly"; Description: "{cm:TypeSqliteOnly}"
Name: "custom"; Description: "{cm:CustomInstallation}"; Flags: iscustom

[Components]
Name: "core"; Description: "{cm:CompCore}"; Types: full sqliteonly custom; Flags: fixed
Name: "pgsql"; Description: "{cm:CompPgsql}"; Types: full
Name: "tools"; Description: "{cm:CompTools}"; Types: full sqliteonly

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Program files and the bundled server are separate components so
; the SQLite-only type really omits the server. The official build
; (build-installer.ps1) fails unless publish\pgsql is staged, so
; skipifsourcedoesntexist only covers a manual ISCC run against a
; publish folder without the server.
#ifdef IncludeDeviceIdentity
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,pgsql\*,StSupp.*,StFix.*,StSrv.*,StUpd.*,StAct.*"; Components: core; Flags: ignoreversion recursesubdirs createallsubdirs
#else
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,pgsql\*,StSupp.*,StFix.*,StSrv.*,StUpd.*,StAct.*,StDevId.exe,StDevId.dll,StDevId.deps.json,StDevId.runtimeconfig.json"; Components: core; Flags: ignoreversion recursesubdirs createallsubdirs
#endif
; Standalone tools (stage 16/17): bound only when staged in the
; publish folder, so the installer is correct with zero, some, or
; all five present. Excluded from core above so deselecting the
; tools component really omits them.
Source: "{#MyPublishDir}\StSupp.*"; DestDir: "{app}"; Excludes: "*.pdb"; Components: tools; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#MyPublishDir}\StFix.*"; DestDir: "{app}"; Excludes: "*.pdb"; Components: tools; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#MyPublishDir}\StSrv.*"; DestDir: "{app}"; Excludes: "*.pdb"; Components: tools; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#MyPublishDir}\StUpd.*"; DestDir: "{app}"; Excludes: "*.pdb"; Components: tools; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#MyPublishDir}\StAct.*"; DestDir: "{app}"; Excludes: "*.pdb"; Components: tools; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#MyPublishDir}\pgsql\*"; DestDir: "{app}\pgsql"; Excludes: "*.pdb"; Components: pgsql; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"; WorkingDir: "{app}"
Name: "{group}\{cm:ToolSupp}"; Filename: "{app}\StSupp.exe"; WorkingDir: "{app}"; Check: ToolInstalled('StSupp.exe')
Name: "{group}\{cm:ToolFix}"; Filename: "{app}\StFix.exe"; WorkingDir: "{app}"; Check: ToolInstalled('StFix.exe')
Name: "{group}\{cm:ToolSrv}"; Filename: "{app}\StSrv.exe"; WorkingDir: "{app}"; Check: ToolInstalled('StSrv.exe')
Name: "{group}\{cm:ToolUpd}"; Filename: "{app}\StUpd.exe"; WorkingDir: "{app}"; Check: ToolInstalled('StUpd.exe')
Name: "{group}\{cm:ToolAct}"; Filename: "{app}\StAct.exe"; WorkingDir: "{app}"; Check: ToolInstalled('StAct.exe')
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
; Tool icons above are localized and created only when the tool
; was actually installed (Check: ToolInstalled).

[Registry]
; Explorer right-click verbs on the program (stage 17): created
; only when the tool was actually installed, removed on uninstall.
; A taskbar/Start jump list is app code, not installer code.
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechSupp"; ValueType: string; ValueName: ""; ValueData: "{cm:ToolSupp}"; Flags: uninsdeletekey; Check: ToolInstalled('StSupp.exe')
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechSupp\command"; ValueType: string; ValueName: ""; ValueData: """{app}\StSupp.exe"""; Flags: uninsdeletekey; Check: ToolInstalled('StSupp.exe')
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechFix"; ValueType: string; ValueName: ""; ValueData: "{cm:ToolFix}"; Flags: uninsdeletekey; Check: ToolInstalled('StFix.exe')
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechFix\command"; ValueType: string; ValueName: ""; ValueData: """{app}\StFix.exe"""; Flags: uninsdeletekey; Check: ToolInstalled('StFix.exe')
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechSrv"; ValueType: string; ValueName: ""; ValueData: "{cm:ToolSrv}"; Flags: uninsdeletekey; Check: ToolInstalled('StSrv.exe')
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechSrv\command"; ValueType: string; ValueName: ""; ValueData: """{app}\StSrv.exe"""; Flags: uninsdeletekey; Check: ToolInstalled('StSrv.exe')
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechUpd"; ValueType: string; ValueName: ""; ValueData: "{cm:ToolUpd}"; Flags: uninsdeletekey; Check: ToolInstalled('StUpd.exe')
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechUpd\command"; ValueType: string; ValueName: ""; ValueData: """{app}\StUpd.exe"""; Flags: uninsdeletekey; Check: ToolInstalled('StUpd.exe')
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechAct"; ValueType: string; ValueName: ""; ValueData: "{cm:ToolAct}"; Flags: uninsdeletekey; Check: ToolInstalled('StAct.exe')
Root: HKLM; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\ShouTechAct\command"; ValueType: string; ValueName: ""; ValueData: """{app}\StAct.exe"""; Flags: uninsdeletekey; Check: ToolInstalled('StAct.exe')


; Backup file association (owner 2026-12-31): double-clicking a
; ShouTech backup (.stb) or encrypted package (.stei) opens
; ShouTech exclusively (machine ProgId + OpenWithProgids, program
; icon, quoted "%1"). Windows still protects a per-user default
; choice (UserChoice hash) - the installer registers the handler,
; it cannot seize a choice the user made. Association is only the
; default opener; the AES-256-GCM encryption is the protection.
; Uninstall removes these registrations only, never company data.
Root: HKLM; Subkey: "Software\Classes\.stb"; ValueType: string; ValueName: ""; ValueData: "ShouTech.Backup.1"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\.stb\OpenWithProgids"; ValueType: string; ValueName: "ShouTech.Backup.1"; ValueData: ""; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\ShouTech.Backup.1"; ValueType: string; ValueName: ""; ValueData: "{cm:BackupFileType}"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\ShouTech.Backup.1\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\ShouTech.Backup.1\shell"; ValueType: string; ValueName: ""; ValueData: "open"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\ShouTech.Backup.1\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\.stei"; ValueType: string; ValueName: ""; ValueData: "ShouTech.Package.1"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\.stei\OpenWithProgids"; ValueType: string; ValueName: "ShouTech.Package.1"; ValueData: ""; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\ShouTech.Package.1"; ValueType: string; ValueName: ""; ValueData: "{cm:PackageFileType}"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\ShouTech.Package.1\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\ShouTech.Package.1\shell"; ValueType: string; ValueName: ""; ValueData: "open"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\ShouTech.Package.1\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey

[Run]
; Vendor activation (ShouTech employees only): sets the bundled
; PostgreSQL password. Unchecked by default so a customer running
; the installer never reaches it; the installing employee checks
; it. Offered only when the bundled server component was installed.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--vendor-activate-postgres"; Description: "{cm:VendorActivate}"; Components: pgsql; Flags: postinstall skipifsilent unchecked
Filename: "{app}\StAct.exe"; Description: "{cm:ToolAct}"; Flags: nowait postinstall skipifsilent unchecked; Check: ToolInstalled('StAct.exe')
Filename: "{app}\StSupp.exe"; Description: "{cm:ToolSupp}"; Flags: nowait postinstall skipifsilent unchecked; Check: ToolInstalled('StSupp.exe')
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:RunAfterInstall}"; Flags: nowait postinstall skipifsilent

; Protection upgrade rule (docs/PROTECTION.md): program data now
; ships encrypted in ShouTech.stpk. An upgrade over an older
; plaintext installation must remove the old loose files, or they
; would remain readable beside the pack. That deletion runs in
; CurStepChanged at ssPostInstall, NOT in an InstallDelete section:
; InstallDelete entries are processed before installation and are
; not rolled back, so a cancelled or failed upgrade would have
; deleted the previous installation's files and left it broken.
; After a successful install the deletion is safe; company data
; lives outside {app} and is never touched here.

[UninstallDelete]
Type: files; Name: "{app}\installer-language.txt"

[Code]
var
  EulaReachedBottom: Boolean;
  EulaTimer: LongWord;
  EulaHint: TNewStaticText;
  WelcomePage: TOutputMsgMemoWizardPage;
  RequirementsPage: TOutputMsgMemoWizardPage;
  DatabasePage: TInputOptionWizardPage;
  PathsPage: TOutputMsgMemoWizardPage;
  ExistingInstall: Boolean;
  InstallSizeLabel: TNewStaticText;
  PreviousVersion: String;
  PreviousLocation: String;

{ Custom messages use %n for line breaks so one message can hold
  a whole guidance block in each language. }
function ExpandLines(const Name: String): String;
begin
  Result := CustomMessage(Name);
  StringChangeEx(Result, '%n', #13#10, True);
end;

{ Upgrade/repair detection: a previous per-machine (or per-user)
  uninstall registration for this AppId means Setup is upgrading
  or repairing, not installing fresh. The wizard wording and the
  setup log both use this, and company data is kept either way. }
procedure DetectExistingInstall;
var
  Key: String;
begin
  ExistingInstall := False;
  PreviousVersion := '';
  PreviousLocation := '';
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' +
    '{7E3A9C41-5B2D-4F08-9A6E-2C1D8B47F530}_is1';
  if RegQueryStringValue(HKLM, Key, 'DisplayVersion',
       PreviousVersion) or
     RegQueryStringValue(HKCU, Key, 'DisplayVersion',
       PreviousVersion) then
  begin
    ExistingInstall := True;
    if not RegQueryStringValue(HKLM, Key, 'InstallLocation',
         PreviousLocation) then
      RegQueryStringValue(HKCU, Key, 'InstallLocation',
        PreviousLocation);
  end;
end;

function ExistingInstallText: String;
begin
  if ExistingInstall then
    Result := FmtMessage(CustomMessage('UpgradeDetected'),
      [PreviousVersion])
  else
    Result := CustomMessage('FreshInstall');
end;

{ The language chosen in the first window, as the program's
  language code (UsrPref.Lang). Recorded for the program at the
  end of a successful installation, see CurStepChanged. }
function InstallerLanguageCode: String;
begin
  if ActiveLanguage = 'arabic' then
    Result := 'ar'
  else if ActiveLanguage = 'french' then
    Result := 'fr'
  else if ActiveLanguage = 'turkish' then
    Result := 'tr'
  else
    Result := 'en';
end;

{ EULA follows the chosen language. The shipped agreement is one
  bilingual document (English half, separator, Arabic half), so
  the memo is reordered in place: Arabic first for an Arabic
  setup, English first otherwise. French and Turkish have no
  approved agreement translation yet, so they read the English
  text with the Arabic text following in the same document, and
  the license page says so explicitly. The full document is
  always shown and the scroll-to-end gate covers all of it. }
procedure OrderEulaForLanguage;
var
  Separator: String;
  Text: String;
  FirstHalf: String;
  SecondHalf: String;
  PosSep: Integer;
begin
  Log('Setup language: ' + ActiveLanguage + ' (' +
    InstallerLanguageCode + ').');
  if ActiveLanguage <> 'arabic' then
  begin
    Log('EULA shown English first, Arabic following.');
    Exit;
  end;
  Separator :=
    '----------------------------------------------------------------';
  Text := WizardForm.LicenseMemo.Lines.Text;
  PosSep := Pos(Separator, Text);
  if PosSep = 0 then
  begin
    Log('EULA separator not found, text left as shipped.');
    Exit;
  end;
  FirstHalf := Trim(Copy(Text, 1, PosSep - 1));
  SecondHalf := Trim(Copy(Text, PosSep + Length(Separator),
    Length(Text)));
  WizardForm.LicenseMemo.Lines.Text := SecondHalf + #13#10#13#10 +
    Separator + #13#10#13#10 + FirstHalf + #13#10;
  WizardForm.LicenseMemo.SelStart := 0;
  Log('EULA shown Arabic first, English following.');
end;

{ A standalone tool counts as installed only when its exe really
  landed in {app}; shortcuts, right-click verbs, and finish-page
  options for absent tools are never created. }
function ToolInstalled(const ExeName: String): Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\' + ExeName));
end;

function DatabaseChoiceText: String;
begin
  case DatabasePage.SelectedValueIndex of
    1: Result := CustomMessage('DbPostgres');
    2: Result := CustomMessage('DbExternal');
  else
    Result := CustomMessage('DbSqlite');
  end;
end;

{ Scroll-to-bottom EULA acceptance (owner directive 2026-12-10):
  the accept radio stays disabled until the license memo is
  scrolled to the bottom. The memo exposes no scroll event, so
  while the license page is active a short timer polls the
  Windows scroll position; keyboard, mouse wheel, scrollbar drag
  and touch all move that same position. Once the bottom is
  reached the gate latches, so scrolling back up does not trap
  the user. If the whole text fits, accept enables immediately. }
const
  SB_VERT = 1;
  SIF_ALL = 23; { SIF_RANGE or SIF_PAGE or SIF_POS or SIF_TRACKPOS }

type
  TScrollInfo = record
    cbSize: Cardinal;
    fMask: Cardinal;
    nMin: Integer;
    nMax: Integer;
    nPage: Cardinal;
    nPos: Integer;
    nTrackPos: Integer;
  end;

function GetScrollInfo(hWnd: HWND; nBar: Integer;
  var lpScrollInfo: TScrollInfo): BOOL;
  external 'GetScrollInfo@user32.dll stdcall';
function SetTimer(hWnd, nIDEvent, uElapse, lpTimerFunc: LongWord): LongWord;
  external 'SetTimer@user32.dll stdcall';
function KillTimer(hWnd, nIDEvent: LongWord): LongWord;
  external 'KillTimer@user32.dll stdcall';

procedure UpdateEulaGate;
var
  Info: TScrollInfo;
  BottomPos: Integer;
begin
  if EulaReachedBottom then
  begin
    WizardForm.LicenseAcceptedRadio.Enabled := True;
    Exit;
  end;
  Info.cbSize := SizeOf(Info);
  Info.fMask := SIF_ALL;
  Info.nMin := 0;
  Info.nMax := 0;
  Info.nPage := 0;
  Info.nPos := 0;
  Info.nTrackPos := 0;
  if GetScrollInfo(WizardForm.LicenseMemo.Handle, SB_VERT, Info) then
  begin
    BottomPos := Info.nMax - Integer(Info.nPage) + 1;
    if (Info.nPage = 0) or (BottomPos <= Info.nMin) or
       (Info.nPos >= BottomPos) or (Info.nTrackPos >= BottomPos) then
    begin
      EulaReachedBottom := True;
      WizardForm.LicenseAcceptedRadio.Enabled := True;
    end;
  end;
end;

procedure EulaTimerProc(H, Msg, IdEvent, Time: LongWord);
begin
  UpdateEulaGate;
end;

procedure StopEulaTimer;
begin
  if EulaTimer <> 0 then
  begin
    KillTimer(0, EulaTimer);
    EulaTimer := 0;
  end;
end;

{ Numeric dotted-version compare: >0 when A is newer than B,
  <0 when older, 0 when equal. Non-numeric or missing parts count
  as 0, so an unreadable registered version never blocks repair. }
function CompareVersions(const A, B: String): Integer;
var
  RestA, RestB, PartA, PartB: String;
  NumA, NumB, Code: Integer;
begin
  Result := 0;
  RestA := A;
  RestB := B;
  while (RestA <> '') or (RestB <> '') do
  begin
    if Pos('.', RestA) > 0 then
    begin
      PartA := Copy(RestA, 1, Pos('.', RestA) - 1);
      RestA := Copy(RestA, Pos('.', RestA) + 1, Length(RestA));
    end
    else
    begin
      PartA := RestA;
      RestA := '';
    end;
    if Pos('.', RestB) > 0 then
    begin
      PartB := Copy(RestB, 1, Pos('.', RestB) - 1);
      RestB := Copy(RestB, Pos('.', RestB) + 1, Length(RestB));
    end
    else
    begin
      PartB := RestB;
      RestB := '';
    end;
    Val(PartA, NumA, Code);
    if Code <> 0 then NumA := 0;
    Val(PartB, NumB, Code);
    if Code <> 0 then NumB := 0;
    if NumA <> NumB then
    begin
      if NumA > NumB then Result := 1 else Result := -1;
      Exit;
    end;
  end;
end;

{ Silent installation must not imply acceptance: refuse it unless
  the authorized deployer passes the explicit /ACCEPTEULA switch,
  which records the deployer's assertion of authority to accept
  for the licensee (EULA section 1). }
function InitializeSetup(): Boolean;
var
  I: Integer;
  ExplicitAccept: Boolean;
begin
  Result := True;
  if WizardSilent then
  begin
    ExplicitAccept := False;
    for I := 1 to ParamCount do
      if CompareText(ParamStr(I), '/ACCEPTEULA') = 0 then
        ExplicitAccept := True;
    if not ExplicitAccept then
    begin
      Log('Silent installation refused: the license agreement was not ' +
        'accepted. Run interactively and scroll to the end of the ' +
        'agreement, or pass /ACCEPTEULA as the authorized deployer.');
      Result := False;
    end
    else
      Log('Silent installation with explicit /ACCEPTEULA acceptance ' +
        'by the authorized deployer.');
  end;
  DetectExistingInstall;
  if ExistingInstall then
  begin
    Log('Existing installation detected: version ' + PreviousVersion +
      ' at ' + PreviousLocation +
      '. Program files will be replaced (upgrade or repair) and ' +
      'company data outside the program folder will be kept.');
    { Downgrade refusal: an older setup over a newer installation
      would replace the program with one that cannot open company
      databases the newer version already migrated (forward-only
      migrations). Refuse before anything is touched, silent runs
      included; same-version repair stays allowed. }
    if CompareVersions(PreviousVersion, '{#MyAppVersion}') > 0 then
    begin
      Log('Downgrade refused: installed version ' + PreviousVersion +
        ' is newer than this setup ({#MyAppVersion}). Nothing was ' +
        'changed.');
      if not WizardSilent then
        MsgBox(FmtMessage(CustomMessage('DowngradeRefused'),
          [PreviousVersion, '{#MyAppVersion}']),
          mbError, MB_OK);
      Result := False;
    end;
  end
  else
    Log('No existing installation detected. New installation.');
end;

procedure InitializeWizard;
begin
  OrderEulaForLanguage;
  EulaReachedBottom := False;
  EulaTimer := 0;
  WizardForm.LicenseAcceptedRadio.Enabled := False;
  WizardForm.LicenseNotAcceptedRadio.Checked := True;
  EulaHint := TNewStaticText.Create(WizardForm);
  EulaHint.Parent := WizardForm.LicenseMemo.Parent;
  EulaHint.Left := WizardForm.LicenseMemo.Left;
  EulaHint.Width := WizardForm.LicenseMemo.Width;
  WizardForm.LicenseMemo.Height :=
    WizardForm.LicenseMemo.Height - ScaleY(40);
  EulaHint.Top := WizardForm.LicenseMemo.Top +
    WizardForm.LicenseMemo.Height + ScaleY(6);
  EulaHint.Height := ScaleY(34);
  EulaHint.AutoSize := False;
  EulaHint.WordWrap := True;
  EulaHint.Caption := CustomMessage('LicenseLangNote') + ' ' +
    CustomMessage('EulaScrollHint');
  { After the EULA: welcome (with the upgrade/repair verdict),
    then requirements, then folder/components/database/shortcuts/
    ready, then installation with progress. }
  WelcomePage := CreateOutputMsgMemoPage(wpLicense,
    CustomMessage('WelcomeCaption'), CustomMessage('WelcomeDesc'),
    FmtMessage(ExpandLines('WelcomeBody'), ['{#MyAppVersion}']) +
    #13#10#13#10 + ExistingInstallText);
  WelcomePage.RichEditViewer.ReadOnly := True;
  RequirementsPage := CreateOutputMsgMemoPage(WelcomePage.ID,
    CustomMessage('ReqCaption'), CustomMessage('ReqDesc'),
    ExpandLines('ReqBody') + #13#10#13#10 + ExistingInstallText);
  RequirementsPage.RichEditViewer.ReadOnly := True;
  { Database guidance after the components page, so the choice
    can be checked against the bundled-server component. SQLite
    is preselected. The page creates nothing and asks for no
    password: bundled PostgreSQL is activated afterwards by a
    ShouTech employee only, and an external server keeps its
    existing password, entered later in the program. }
  DatabasePage := CreateInputOptionPage(wpSelectComponents,
    CustomMessage('DbCaption'), CustomMessage('DbDesc'),
    CustomMessage('DbSub'), True, False);
  DatabasePage.Add(CustomMessage('DbSqlite'));
  DatabasePage.Add(CustomMessage('DbPostgres'));
  DatabasePage.Add(CustomMessage('DbExternal'));
  DatabasePage.SelectedValueIndex := 0;
  { Data/backup folders page after database guidance: shown with
    their real fixed per-user paths, not offered as a choice Setup
    cannot honor (AppPaths is fixed; Setup may run as another
    administrator than the end user). }
  PathsPage := CreateOutputMsgMemoPage(DatabasePage.ID,
    CustomMessage('PathsCaption'), CustomMessage('PathsDesc'),
    ExpandLines('PathsBody'));
  PathsPage.RichEditViewer.ReadOnly := True;
  { Simple modern installing page (owner 2026-12-31): strength
    in simplicity. No old-style file-by-file listing - the file
    name label is hidden, and one dynamic progress bar at the
    bottom of the window is the guide, driven by real installed
    size against total program size (CurInstallProgressChanged
    reports bytes), with the sizes and percent under it. }
  WizardForm.FilenameLabel.Visible := False;
  WizardForm.ProgressGauge.Top :=
    WizardForm.FilenameLabel.Top + ScaleY(28);
  InstallSizeLabel := TNewStaticText.Create(WizardForm);
  InstallSizeLabel.Parent := WizardForm.ProgressGauge.Parent;
  InstallSizeLabel.Left := WizardForm.ProgressGauge.Left;
  InstallSizeLabel.Width := WizardForm.ProgressGauge.Width;
  InstallSizeLabel.Top := WizardForm.ProgressGauge.Top +
    WizardForm.ProgressGauge.Height + ScaleY(6);
  InstallSizeLabel.Caption := '';
end;

{ Real progress by size: CurProgress/MaxProgress are the bytes
  installed so far against the total bytes to install. The bar
  itself is Inno's gauge (smooth, bottom of the window); this
  label states the sizes and percent, nothing file-by-file. }
procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
var
  Percent: Integer;
begin
  if MaxProgress <= 0 then
    Exit;
  Percent := (CurProgress * 100) div MaxProgress;
  if Percent > 100 then
    Percent := 100;
  InstallSizeLabel.Caption := FmtMessage(
    CustomMessage('InstallingSize'),
    [IntToStr(CurProgress div 1048576),
     IntToStr(MaxProgress div 1048576),
     IntToStr(Percent)]);
end;

{ Ready summary: the standard folder/type/components/group/tasks
  sections, plus the database guidance choice, the upgrade or
  repair verdict, and the error/rollback guidance. }
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo,
  MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo,
  MemoTasksInfo: String): String;
begin
  Result := '';
  if MemoUserInfoInfo <> '' then
    Result := Result + MemoUserInfoInfo + NewLine + NewLine;
  if MemoDirInfo <> '' then
    Result := Result + MemoDirInfo + NewLine + NewLine;
  if MemoTypeInfo <> '' then
    Result := Result + MemoTypeInfo + NewLine + NewLine;
  if MemoComponentsInfo <> '' then
    Result := Result + MemoComponentsInfo + NewLine + NewLine;
  if MemoGroupInfo <> '' then
    Result := Result + MemoGroupInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then
    Result := Result + MemoTasksInfo + NewLine + NewLine;
  Result := Result + CustomMessage('DbReadyPrefix') + NewLine +
    Space + DatabaseChoiceText + NewLine + NewLine +
    CustomMessage('PathsReadyPrefix') + NewLine +
    Space + '%LOCALAPPDATA%\ShouTech\Data' + NewLine +
    Space + '%LOCALAPPDATA%\ShouTech\Backups' + NewLine + NewLine +
    ExistingInstallText + NewLine + NewLine +
    ExpandLines('ReadyExtra');
end;

{ Last check before files are touched. Returning a message shows
  the preparing page with that guidance instead of installing a
  combination that cannot work. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  NeedsRestart := False;
  Result := '';
  Log('Database guidance choice index: ' +
    IntToStr(DatabasePage.SelectedValueIndex) +
    ' (0=SQLite default, 1=bundled PostgreSQL, ' +
    '2=external PostgreSQL). Guidance only: no company or ' +
    'database is created by Setup.');
  if (DatabasePage.SelectedValueIndex = 1) and
     (not WizardIsComponentSelected('pgsql')) then
    Result := CustomMessage('DbPostgresNeedsComponent');
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpLicense then
  begin
    UpdateEulaGate;
    if EulaTimer = 0 then
      EulaTimer := SetTimer(0, 0, 100, CreateCallback(@EulaTimerProc));
  end
  else
    StopEulaTimer;
end;

function BitLockerProtectionOn: Boolean;
var
  ResultCode: Integer;
  TmpFile: String;
  Output: AnsiString;
begin
  Result := False;
  TmpFile := ExpandConstant('{tmp}\shoutech-bde.txt');
  if Exec(ExpandConstant('{cmd}'),
       '/C manage-bde -status ' + ExpandConstant('{sd}') +
       ' > "' + TmpFile + '" 2>&1', '', SW_HIDE,
       ewWaitUntilTerminated, ResultCode) then
  begin
    if LoadStringFromFile(TmpFile, Output) then
      Result := (Pos('Protection On', String(Output)) > 0) or
                (Pos('Fully Encrypted', String(Output)) > 0);
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpLicense then
  begin
    UpdateEulaGate;
    if (not EulaReachedBottom) or
       (not WizardForm.LicenseAcceptedRadio.Checked) then
    begin
      if not EulaReachedBottom then
        MsgBox(CustomMessage('EulaScrollHint'),
          mbInformation, MB_OK);
      Result := False;
    end;
  end;
  if CurPageID = DatabasePage.ID then
  begin
    if (DatabasePage.SelectedValueIndex = 1) and
       (not WizardIsComponentSelected('pgsql')) then
    begin
      MsgBox(CustomMessage('DbPostgresNeedsComponent'),
        mbInformation, MB_OK);
      Result := False;
    end;
    { PostgreSQL is not encrypted inside the database engine.
      Owner 2026-12-30: never ask the user to upgrade Windows or
      accept an unencrypted database; the developer protects the
      databases on every supported device. Until an in-program
      PostgreSQL encryption layer is proven, PostgreSQL is not
      offered for creation without detected BitLocker / Device
      Encryption; encrypted SQLite is the default. }
    if (DatabasePage.SelectedValueIndex = 1) and Result then
    begin
      if not BitLockerProtectionOn then
      begin
        MsgBox('PostgreSQL cannot be created on this device without ' +
          'proven encryption at rest, and BitLocker / Device ' +
          'Encryption was not detected. ShouTech never creates an ' +
          'unencrypted PostgreSQL company. Please use encrypted ' +
          'SQLite (the default).',
          mbInformation, MB_OK);
        Result := False;
      end;
    end;
  end;
end;

procedure DeinitializeSetup;
begin
  StopEulaTimer;
end;

{ Installation stages and the recorded language. The progress
  bar, current file name, and stage labels on the installing page
  are driven by Setup itself. At ssPostInstall (files installed,
  nothing rolled back) the language chosen in the first window is
  recorded in {app}\installer-language.txt. The installer runs
  elevated and may be running as a different administrator, so it
  must not write the end user's userprefs.json directly: the
  program consumes this seed on first run and records it in the
  existing per-user preferences (UsrPref Lang/LangSet), only when
  the user has not already chosen a language in the program. }
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Started: Boolean;
begin
  if CurStep = ssInstall then
    Log('Stage: installing program files.');
  if CurStep = ssPostInstall then
  begin
    Log('Stage: finishing installation.');
    { Legacy plaintext cleanup (see the note where the InstallDelete section
      used to be): only now, after the new program files are fully
      installed, remove an older installation's loose plaintext
      program data so it does not stay readable beside
      ShouTech.stpk. A cancelled/rolled-back install never reaches
      here, so the previous installation stays intact. }
    DeleteFile(ExpandConstant('{app}\cfg\appset.json'));
    DelTree(ExpandConstant('{app}\Resources\Lang'), True, True, True);
    DelTree(ExpandConstant('{app}\Resources\Errors'), True, True, True);
    DelTree(ExpandConstant('{app}\Resources\COA'), True, True, True);
    DelTree(ExpandConstant('{app}\Resources\Currencies'), True, True, True);
    DelTree(ExpandConstant('{app}\dba'), True, True, True);
    DelTree(ExpandConstant('{app}\docs'), True, True, True);
    DelTree(ExpandConstant('{app}\*.pdb'), False, True, False);
    Log('Legacy plaintext program files removed after successful ' +
      'installation (company data untouched).');
    if SaveStringToFile(
         ExpandConstant('{app}\installer-language.txt'),
         InstallerLanguageCode + #13#10, False) then
      Log('Installer language recorded for first run: ' +
        InstallerLanguageCode + '.')
    else
      Log('Could not record the installer language in ' +
        ExpandConstant('{app}\installer-language.txt') +
        '. The program will use its default language.');
#ifdef IncludeDeviceIdentity
    { StDevId is intentionally not installed or registered in
      customer packages until its receiving server exists. }
    if FileExists(ExpandConstant('{app}\StDevId.exe')) then
    begin
      Started := ExecAsOriginalUser(ExpandConstant('{app}\StDevId.exe'),
        '--install --home "' + ExpandConstant('{app}') + '"',
        ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
      if (not Started) or (ResultCode <> 0) then
        MsgBox('The device identity background task could not be installed.',
          mbInformation, MB_OK);
    end;
#endif
  end;
  if CurStep = ssDone then
    Log('Stage: installation complete.');
end;

{ Uninstall removes the program, its tools, and its shortcuts
  only. Company databases, the company index (coms.stci),
  backups, and the opaque containers under
  %LOCALAPPDATA%\ShouTech\Data and Backups ALWAYS remain
  untouched: a client may uninstall because the program itself
  has a fault, and the data is the jewel of the program. There
  is no delete-company-data option. }
function InitializeUninstall(): Boolean;
begin
  Result := True;
  Log('Uninstall removes program/tools/shortcuts only; company ' +
    'databases, company index, backups, and containers under ' +
    '%LOCALAPPDATA%\ShouTech\Data and Backups always remain.');
  if not UninstallSilent then
    MsgBox(ExpandLines('UninstallDataKept'), mbInformation, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  Queried: Boolean;
  Removed: Boolean;
begin
  if CurUninstallStep = usUninstall then
  begin
    { Only remove the task when it exists, so a normal customer
      uninstall (where it was never installed) shows no error. }
    Queried := Exec(ExpandConstant('{sys}\\schtasks.exe'),
      '/Query /TN "ShouTech Device Identity"', '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode);
    if Queried and (ResultCode = 0) then
    begin
      Removed := Exec(ExpandConstant('{sys}\\schtasks.exe'),
        '/Delete /TN "ShouTech Device Identity" /F', '', SW_HIDE,
        ewWaitUntilTerminated, ResultCode);
      if (not Removed) or (ResultCode <> 0) then
        MsgBox(CustomMessage('UninstallTaskRemoveFailed'),
          mbInformation, MB_OK);
    end;
  end;
end;
