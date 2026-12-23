using System.IO;
using Microsoft.Data.Sqlite;
namespace FeniksBagan.Data;
public static class Database
{
    public static string ConnectionString
    {
        get {
            string? overridePath = Environment.GetEnvironmentVariable("FENIKSBAGAN_DB_PATH");
            string path;
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                path = Path.GetFullPath(overridePath);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            }
            else
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeniksBagan");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, "feniksbagan.db");
            }
            return new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = true }.ToString();
        }
    }
    public static void Initialize()
    {
        using var c = new SqliteConnection(ConnectionString); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"PRAGMA journal_mode=WAL;
PRAGMA synchronous=FULL;
PRAGMA foreign_keys=ON;
PRAGMA busy_timeout=5000;
CREATE TABLE IF NOT EXISTS Users(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, DisplayName TEXT NOT NULL,
 Login TEXT NOT NULL COLLATE NOCASE UNIQUE,
 Role TEXT NOT NULL CHECK(Role IN ('Administrator','Cashier','Cook')),
 CredentialSalt TEXT NOT NULL, CredentialHash TEXT NOT NULL,
 IsActive INTEGER NOT NULL DEFAULT 1, CreatedAt TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS Guests(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, FullName TEXT NOT NULL,
 Phone TEXT NOT NULL UNIQUE, BirthDate TEXT NOT NULL, Preferences TEXT);
CREATE TABLE IF NOT EXISTS Orders(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, OrderNumber TEXT NOT NULL UNIQUE,
 GuestId INTEGER NOT NULL REFERENCES Guests(Id),
 PickupType TEXT NOT NULL CHECK(PickupType IN ('Pickup','Delivery')),
 PickupDate TEXT, PickupTime TEXT NOT NULL, CookingStatus TEXT NOT NULL DEFAULT 'InProgress',
 HandoverStatus TEXT NOT NULL DEFAULT 'NotIssued', PaymentStatus TEXT NOT NULL DEFAULT 'Unpaid',
 IsCancelled INTEGER NOT NULL DEFAULT 0, CancelledAt TEXT,
 CancelledByUserId INTEGER REFERENCES Users(Id), CancellationReason TEXT NOT NULL DEFAULT '',
 CreatedAt TEXT NOT NULL, IssuedAt TEXT, TotalAmount TEXT NOT NULL DEFAULT '0', Comment TEXT);
CREATE TABLE IF NOT EXISTS Payments(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, OrderId INTEGER NOT NULL REFERENCES Orders(Id),
 Method TEXT NOT NULL, Amount TEXT NOT NULL, CreatedAt TEXT NOT NULL, IsVoided INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS Refunds(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, OrderId INTEGER NOT NULL REFERENCES Orders(Id),
 Amount TEXT NOT NULL, Method TEXT NOT NULL, CreatedAt TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS DraftOrders(
 Id INTEGER PRIMARY KEY AUTOINCREMENT,
 UserId INTEGER NOT NULL REFERENCES Users(Id),
 GuestId INTEGER REFERENCES Guests(Id),
 PickupType TEXT,
 PickupDate TEXT,
 PickupTime TEXT,
 CreatedAt TEXT NOT NULL,
 UpdatedAt TEXT NOT NULL,
 Status TEXT NOT NULL DEFAULT 'Active',
 UNIQUE(UserId, Status));
CREATE TABLE IF NOT EXISTS GuestAddresses(
 Id INTEGER PRIMARY KEY AUTOINCREMENT,
 GuestId INTEGER NOT NULL REFERENCES Guests(Id),
 Address TEXT NOT NULL,
 IsDefault INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS MenuCategories(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE, SortOrder INTEGER NOT NULL DEFAULT 0,
 Icon TEXT NOT NULL DEFAULT '', PhotoPath TEXT);
CREATE TABLE IF NOT EXISTS MenuDishes(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, CategoryId INTEGER NOT NULL REFERENCES MenuCategories(Id),
 Name TEXT NOT NULL, Price TEXT NOT NULL, Weight TEXT NOT NULL DEFAULT '', PhotoPath TEXT);
CREATE TABLE IF NOT EXISTS Modifiers(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL UNIQUE, Price TEXT NOT NULL DEFAULT '0');
CREATE TABLE IF NOT EXISTS DishModifiers(
 DishId INTEGER NOT NULL REFERENCES MenuDishes(Id) ON DELETE CASCADE,
 ModifierId INTEGER NOT NULL REFERENCES Modifiers(Id) ON DELETE CASCADE,
 PRIMARY KEY(DishId, ModifierId));
CREATE TABLE IF NOT EXISTS DraftItems(
 Id INTEGER PRIMARY KEY AUTOINCREMENT, DraftOrderId INTEGER NOT NULL REFERENCES DraftOrders(Id) ON DELETE CASCADE,
 DishId INTEGER NOT NULL REFERENCES MenuDishes(Id), DishName TEXT NOT NULL,
 BasePrice TEXT NOT NULL, Weight TEXT NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1);
CREATE TABLE IF NOT EXISTS DraftItemModifiers(
 DraftItemId INTEGER NOT NULL REFERENCES DraftItems(Id) ON DELETE CASCADE,
 ModifierId INTEGER NOT NULL REFERENCES Modifiers(Id), ModifierName TEXT NOT NULL, Price TEXT NOT NULL,
 PRIMARY KEY(DraftItemId, ModifierId));";
        cmd.ExecuteNonQuery();
        // Versioned, additive migrations: existing user data is never dropped.
        using var migration = c.CreateCommand();
        migration.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(migration.ExecuteScalar());
        if (version < 1)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "MenuCategories", "Icon", "TEXT NOT NULL DEFAULT ''");
            AddColumnIfMissing(c, tx, "MenuCategories", "PhotoPath", "TEXT");
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=1;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 2)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "MenuCategories", "IsActive", "INTEGER NOT NULL DEFAULT 1");
            AddColumnIfMissing(c, tx, "MenuDishes", "IsActive", "INTEGER NOT NULL DEFAULT 1");
            AddColumnIfMissing(c, tx, "Modifiers", "IsActive", "INTEGER NOT NULL DEFAULT 1");
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=2;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 3)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "DraftItems", "PhotoPath", "TEXT");
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=3;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 4)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "DraftOrders", "SubtotalAmount", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "DraftOrders", "DiscountAmount", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "DraftOrders", "DiscountPercent", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "DraftOrders", "DiscountDetails", "TEXT NOT NULL DEFAULT ''");
            AddColumnIfMissing(c, tx, "DraftOrders", "Rolling30Spend", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "Orders", "SubtotalAmount", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "Orders", "DiscountAmount", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "Orders", "DiscountPercent", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "Orders", "DiscountDetails", "TEXT NOT NULL DEFAULT ''");
            AddColumnIfMissing(c, tx, "Orders", "WelcomeDiscountApplied", "INTEGER NOT NULL DEFAULT 0");
            AddColumnIfMissing(c, tx, "Orders", "LoyaltyDiscountPercent", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "Orders", "BirthdayDiscountApplied", "INTEGER NOT NULL DEFAULT 0");
            using var index = c.CreateCommand();
            index.Transaction = tx;
            index.CommandText = "CREATE INDEX IF NOT EXISTS IX_Orders_Guest_CreatedAt ON Orders(GuestId, CreatedAt); CREATE INDEX IF NOT EXISTS IX_Payments_Order_Active ON Payments(OrderId, IsVoided); CREATE INDEX IF NOT EXISTS IX_Refunds_Order ON Refunds(OrderId);";
            index.ExecuteNonQuery();
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=4;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 5)
        {
            using var tx = c.BeginTransaction();
            using (var schema = c.CreateCommand())
            {
                schema.Transaction = tx;
                schema.CommandText = @"
CREATE TABLE IF NOT EXISTS DeliverySettings(
    Id INTEGER PRIMARY KEY CHECK(Id=1),
    TownTariff TEXT NOT NULL DEFAULT '0');
INSERT OR IGNORE INTO DeliverySettings(Id,TownTariff) VALUES(1,'0');
CREATE TABLE IF NOT EXISTS DeliveryVillages(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Name TEXT NOT NULL COLLATE NOCASE UNIQUE,
    Tariff TEXT NOT NULL,
    IsActive INTEGER NOT NULL DEFAULT 1);
";
                schema.ExecuteNonQuery();
            }
            AddColumnIfMissing(c, tx, "DraftOrders", "DeliveryArea", "TEXT");
            AddColumnIfMissing(c, tx, "DraftOrders", "DeliveryVillageId", "INTEGER REFERENCES DeliveryVillages(Id)");
            AddColumnIfMissing(c, tx, "DraftOrders", "DeliveryAddress", "TEXT");
            AddColumnIfMissing(c, tx, "DraftOrders", "DeliveryFee", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "Orders", "DeliveryArea", "TEXT");
            AddColumnIfMissing(c, tx, "Orders", "DeliveryVillageId", "INTEGER REFERENCES DeliveryVillages(Id)");
            AddColumnIfMissing(c, tx, "Orders", "DeliveryAddress", "TEXT");
            AddColumnIfMissing(c, tx, "Orders", "DeliveryFee", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "GuestAddresses", "DeliveryArea", "TEXT NOT NULL DEFAULT 'Town'");
            AddColumnIfMissing(c, tx, "GuestAddresses", "VillageId", "INTEGER REFERENCES DeliveryVillages(Id)");
            using (var index = c.CreateCommand())
            {
                index.Transaction = tx;
                index.CommandText = "CREATE INDEX IF NOT EXISTS IX_GuestAddresses_Guest ON GuestAddresses(GuestId, IsDefault DESC, Id DESC); CREATE INDEX IF NOT EXISTS IX_DeliveryVillages_Active ON DeliveryVillages(IsActive, Name);";
                index.ExecuteNonQuery();
            }
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=5;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 6)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "DraftOrders", "Comment", "TEXT");
            AddColumnIfMissing(c, tx, "Orders", "DeliveryVillageName", "TEXT");
            AddColumnIfMissing(c, tx, "Orders", "GuestName", "TEXT");
            AddColumnIfMissing(c, tx, "Orders", "GuestPhone", "TEXT");
            AddColumnIfMissing(c, tx, "Orders", "Rolling30Spend", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "Orders", "WelcomeDiscountReleased", "INTEGER NOT NULL DEFAULT 0");
            using (var schema = c.CreateCommand())
            {
                schema.Transaction = tx;
                schema.CommandText = @"
CREATE TABLE IF NOT EXISTS OrderItems(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    OrderId INTEGER NOT NULL REFERENCES Orders(Id) ON DELETE CASCADE,
    DishId INTEGER NOT NULL REFERENCES MenuDishes(Id),
    DishName TEXT NOT NULL,
    BasePrice TEXT NOT NULL,
    Weight TEXT NOT NULL DEFAULT '',
    PhotoPath TEXT,
    Quantity INTEGER NOT NULL CHECK(Quantity > 0),
    ModifiersTotal TEXT NOT NULL DEFAULT '0',
    LineTotal TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS OrderItemModifiers(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    OrderItemId INTEGER NOT NULL REFERENCES OrderItems(Id) ON DELETE CASCADE,
    ModifierId INTEGER NOT NULL REFERENCES Modifiers(Id),
    ModifierName TEXT NOT NULL,
    Price TEXT NOT NULL,
    UNIQUE(OrderItemId,ModifierId));
CREATE TABLE IF NOT EXISTS FinalizedDrafts(
    DraftId INTEGER PRIMARY KEY,
    UserId INTEGER NOT NULL REFERENCES Users(Id),
    OrderId INTEGER NOT NULL UNIQUE REFERENCES Orders(Id),
    FinalizedAt TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS IX_OrderItems_Order ON OrderItems(OrderId,Id);
CREATE INDEX IF NOT EXISTS IX_OrderItemModifiers_Item ON OrderItemModifiers(OrderItemId,Id);
";
                schema.ExecuteNonQuery();
            }
            using (var setVersion = c.CreateCommand())
            {
                setVersion.Transaction = tx;
                setVersion.CommandText = "PRAGMA user_version=6;";
                setVersion.ExecuteNonQuery();
            }
            tx.Commit();
        }
        if (version < 7)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "Payments", "PaymentKey", "TEXT");
            AddColumnIfMissing(c, tx, "Payments", "CreatedByUserId", "INTEGER REFERENCES Users(Id)");
            using (var indexes = c.CreateCommand())
            {
                indexes.Transaction = tx;
                indexes.CommandText = @"
CREATE UNIQUE INDEX IF NOT EXISTS UX_Payments_PaymentKey ON Payments(PaymentKey) WHERE PaymentKey IS NOT NULL;
CREATE INDEX IF NOT EXISTS IX_Payments_Order_CreatedAt ON Payments(OrderId,CreatedAt,Id);
";
                indexes.ExecuteNonQuery();
            }
            using (var setVersion = c.CreateCommand())
            {
                setVersion.Transaction = tx;
                setVersion.CommandText = "PRAGMA user_version=7;";
                setVersion.ExecuteNonQuery();
            }
            tx.Commit();
        }
        if (version < 8)
        {
            using var tx = c.BeginTransaction();
            using var schema = c.CreateCommand();
            schema.Transaction = tx;
            schema.CommandText = @"
CREATE TABLE IF NOT EXISTS ReceiptPrinterSettings(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ReceiptType TEXT NOT NULL UNIQUE CHECK(ReceiptType IN ('Kitchen','Client')),
    PrinterName TEXT NOT NULL DEFAULT '',
    PaperWidthMm INTEGER NOT NULL DEFAULT 80 CHECK(PaperWidthMm IN (58,80)),
    Copies INTEGER NOT NULL DEFAULT 1 CHECK(Copies BETWEEN 1 AND 5),
    IsEnabled INTEGER NOT NULL DEFAULT 0,
    FontSize REAL NOT NULL DEFAULT 10 CHECK(FontSize BETWEEN 7 AND 18),
    TextAlignment TEXT NOT NULL DEFAULT 'Left' CHECK(TextAlignment IN ('Left','Center','Right')),
    LogoPath TEXT);
INSERT OR IGNORE INTO ReceiptPrinterSettings(ReceiptType) VALUES('Kitchen');
INSERT OR IGNORE INTO ReceiptPrinterSettings(ReceiptType) VALUES('Client');
CREATE TABLE IF NOT EXISTS ReceiptPrintJobs(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    OrderId INTEGER REFERENCES Orders(Id),
    PaymentId INTEGER REFERENCES Payments(Id),
    ReceiptType TEXT NOT NULL CHECK(ReceiptType IN ('Kitchen','Payment','Client','Test')),
    Status TEXT NOT NULL CHECK(Status IN ('Printed','Failed')),
    PrinterName TEXT NOT NULL DEFAULT '',
    ErrorMessage TEXT,
    CreatedAt TEXT NOT NULL,
    PrintedAt TEXT);
CREATE INDEX IF NOT EXISTS IX_ReceiptPrintJobs_Order ON ReceiptPrintJobs(OrderId,CreatedAt DESC);
";
            schema.ExecuteNonQuery();
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=8;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 9)
        {
            using var tx = c.BeginTransaction();
            using var schema = c.CreateCommand();
            schema.Transaction = tx;
            schema.CommandText = @"
CREATE TABLE IF NOT EXISTS Shifts(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    OpenedAt TEXT NOT NULL,
    ClosedAt TEXT,
    OpenedByUserId INTEGER NOT NULL REFERENCES Users(Id),
    ClosedByUserId INTEGER REFERENCES Users(Id),
    PrimaryCookUserId INTEGER NOT NULL REFERENCES Users(Id),
    Status TEXT NOT NULL DEFAULT 'Open' CHECK(Status IN ('Open','Closed')),
    FixedSalaryPerCook TEXT NOT NULL DEFAULT '1000',
    RevenuePercent TEXT NOT NULL DEFAULT '7',
    GrossPaidRevenue TEXT NOT NULL DEFAULT '0',
    RefundsAmount TEXT NOT NULL DEFAULT '0',
    NetRevenue TEXT NOT NULL DEFAULT '0',
    PercentagePayroll TEXT NOT NULL DEFAULT '0',
    FixedPayroll TEXT NOT NULL DEFAULT '0',
    TotalPayroll TEXT NOT NULL DEFAULT '0');
CREATE UNIQUE INDEX IF NOT EXISTS UX_Shifts_OneOpen ON Shifts(Status) WHERE Status='Open';
CREATE INDEX IF NOT EXISTS IX_Shifts_OpenedAt ON Shifts(OpenedAt);
CREATE TABLE IF NOT EXISTS ShiftCookAssignments(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ShiftId INTEGER NOT NULL REFERENCES Shifts(Id) ON DELETE CASCADE,
    CookUserId INTEGER NOT NULL REFERENCES Users(Id),
    StartedAt TEXT NOT NULL,
    EndedAt TEXT,
    IsPrimary INTEGER NOT NULL DEFAULT 0,
    FixedSalaryEligible INTEGER NOT NULL DEFAULT 1,
    UNIQUE(ShiftId,CookUserId,StartedAt));
CREATE INDEX IF NOT EXISTS IX_ShiftCookAssignments_Shift ON ShiftCookAssignments(ShiftId,StartedAt);
CREATE TABLE IF NOT EXISTS ShiftCookPayroll(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ShiftId INTEGER NOT NULL REFERENCES Shifts(Id) ON DELETE CASCADE,
    CookUserId INTEGER NOT NULL REFERENCES Users(Id),
    WorkedSeconds INTEGER NOT NULL DEFAULT 0,
    FixedAmount TEXT NOT NULL DEFAULT '0',
    PercentageAmount TEXT NOT NULL DEFAULT '0',
    TotalAmount TEXT NOT NULL DEFAULT '0',
    UNIQUE(ShiftId,CookUserId));
";
            schema.ExecuteNonQuery();
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=9;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 10)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "Refunds", "CreatedByUserId", "INTEGER REFERENCES Users(Id)");
            AddColumnIfMissing(c, tx, "Refunds", "RefundKey", "TEXT");
            AddColumnIfMissing(c, tx, "Refunds", "Reason", "TEXT NOT NULL DEFAULT ''");
            using var schema = c.CreateCommand(); schema.Transaction = tx;
            schema.CommandText = @"
CREATE UNIQUE INDEX IF NOT EXISTS UX_Refunds_RefundKey ON Refunds(RefundKey) WHERE RefundKey IS NOT NULL;
CREATE INDEX IF NOT EXISTS IX_Refunds_Order_CreatedAt ON Refunds(OrderId,CreatedAt,Id);
CREATE TABLE IF NOT EXISTS RefundSplits(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    RefundId INTEGER NOT NULL REFERENCES Refunds(Id) ON DELETE CASCADE,
    Method TEXT NOT NULL CHECK(Method IN ('Cash','Card','Transfer')),
    Amount TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS RefundItems(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    RefundId INTEGER NOT NULL REFERENCES Refunds(Id) ON DELETE CASCADE,
    OrderItemId INTEGER NOT NULL REFERENCES OrderItems(Id),
    Quantity INTEGER NOT NULL CHECK(Quantity > 0),
    UNIQUE(RefundId,OrderItemId));
CREATE INDEX IF NOT EXISTS IX_RefundItems_OrderItem ON RefundItems(OrderItemId);
CREATE TABLE IF NOT EXISTS RefundPrintJobs(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    RefundId INTEGER NOT NULL REFERENCES Refunds(Id) ON DELETE CASCADE,
    Status TEXT NOT NULL CHECK(Status IN ('Printed','Failed')),
    PrinterName TEXT NOT NULL DEFAULT '',
    ErrorMessage TEXT,
    CreatedAt TEXT NOT NULL,
    PrintedAt TEXT);
CREATE INDEX IF NOT EXISTS IX_RefundPrintJobs_Refund ON RefundPrintJobs(RefundId,CreatedAt DESC);
";
            schema.ExecuteNonQuery();
            using var setVersion = c.CreateCommand(); setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=10;"; setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 11)
        {
            using var tx = c.BeginTransaction();
            using var indexes = c.CreateCommand(); indexes.Transaction = tx;
            indexes.CommandText = @"
CREATE INDEX IF NOT EXISTS IX_Orders_CreatedAt ON Orders(CreatedAt);
CREATE INDEX IF NOT EXISTS IX_Orders_Guest_CreatedAt_Report ON Orders(GuestId,CreatedAt);
CREATE INDEX IF NOT EXISTS IX_Payments_CreatedAt_Report ON Payments(CreatedAt,IsVoided);
CREATE INDEX IF NOT EXISTS IX_Refunds_CreatedAt_Report ON Refunds(CreatedAt);
CREATE INDEX IF NOT EXISTS IX_OrderItems_DishName ON OrderItems(DishName);
CREATE INDEX IF NOT EXISTS IX_Shifts_ClosedAt ON Shifts(ClosedAt,Status);
";
            indexes.ExecuteNonQuery();
            using var setVersion = c.CreateCommand(); setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=11;"; setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 12)
        {
            using var tx = c.BeginTransaction();
            using var schema = c.CreateCommand(); schema.Transaction = tx;
            schema.CommandText = @"CREATE TABLE IF NOT EXISTS AppSettings(
                Key TEXT PRIMARY KEY, Value TEXT NOT NULL, UpdatedAt TEXT NOT NULL);
                INSERT OR IGNORE INTO AppSettings(Key,Value,UpdatedAt) VALUES
                ('VenueName','ФЕНИКС-БАГАН',datetime('now')),
                ('LogoPath','',datetime('now')),('Theme','Dark',datetime('now')),
                ('FontSize','16',datetime('now')),('UiScale','100',datetime('now')),
                ('BackgroundPath','',datetime('now')),('SoundsEnabled','0',datetime('now')),
                ('SoundVolume','50',datetime('now')),('HotkeyNewOrder','F1',datetime('now')),
                ('HotkeyOrders','F3',datetime('now')),('HotkeyPayment','F4',datetime('now'));
                CREATE TABLE IF NOT EXISTS BackupLog(
                Id INTEGER PRIMARY KEY AUTOINCREMENT, FilePath TEXT NOT NULL,
                CreatedAt TEXT NOT NULL, Status TEXT NOT NULL, ErrorMessage TEXT);";
            schema.ExecuteNonQuery();
            using var setVersion = c.CreateCommand(); setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=12;"; setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 13)
        {
            using var tx = c.BeginTransaction();
            using var schema = c.CreateCommand(); schema.Transaction = tx;
            schema.CommandText = @"
INSERT OR IGNORE INTO AppSettings(Key,Value,UpdatedAt) VALUES
 ('HotkeyCalendar','F2',datetime('now')),
 ('NotifyNewOrder','1',datetime('now')),
 ('NotifyBeforeDue','1',datetime('now')),
 ('NotifyDue','1',datetime('now')),
 ('NotifyRepeatMinutes','5',datetime('now')),
 ('NotifyBeforeMinutes','10',datetime('now'));
CREATE INDEX IF NOT EXISTS IX_Orders_Notification ON Orders(HandoverStatus,CookingStatus,PickupTime);";
            schema.ExecuteNonQuery();
            using var setVersion = c.CreateCommand(); setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=13;"; setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 14)
        {
            using var tx = c.BeginTransaction();
            using var schema = c.CreateCommand(); schema.Transaction = tx;
            schema.CommandText = @"
INSERT OR IGNORE INTO AppSettings(Key,Value,UpdatedAt) VALUES
 ('AutoBackupEnabled','1',datetime('now')),
 ('LastAutomaticBackupAt','',datetime('now'));
CREATE INDEX IF NOT EXISTS IX_BackupLog_CreatedAt ON BackupLog(CreatedAt DESC);
";
            schema.ExecuteNonQuery();
            using var setVersion = c.CreateCommand(); setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=14;"; setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 15)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "Orders", "PickupDate", "TEXT");
            AddColumnIfMissing(c, tx, "DraftOrders", "PickupDate", "TEXT");

            using (var schema = c.CreateCommand())
            {
                schema.Transaction = tx;
                schema.CommandText = @"
UPDATE Orders
SET PickupDate = strftime('%Y-%m-%d', CreatedAt)
WHERE PickupDate IS NULL OR TRIM(PickupDate) = '';
UPDATE DraftOrders
SET PickupDate = strftime('%Y-%m-%d', CreatedAt)
WHERE PickupDate IS NULL OR TRIM(PickupDate) = '';
CREATE INDEX IF NOT EXISTS IX_Orders_PickupDate_Status
ON Orders(PickupDate, HandoverStatus, PickupTime);
CREATE INDEX IF NOT EXISTS IX_DraftOrders_PickupDate
ON DraftOrders(PickupDate, Status);
";
                schema.ExecuteNonQuery();
            }

            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=15;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 16)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "Orders", "IsCancelled", "INTEGER NOT NULL DEFAULT 0");
            AddColumnIfMissing(c, tx, "Orders", "CancelledAt", "TEXT");
            AddColumnIfMissing(c, tx, "Orders", "CancelledByUserId", "INTEGER REFERENCES Users(Id)");
            AddColumnIfMissing(c, tx, "Orders", "CancellationReason", "TEXT NOT NULL DEFAULT ''");

            using (var schema = c.CreateCommand())
            {
                schema.Transaction = tx;
                schema.CommandText = @"
CREATE INDEX IF NOT EXISTS IX_Orders_Cancelled_Status
ON Orders(IsCancelled, HandoverStatus, PickupDate, PickupTime);
CREATE INDEX IF NOT EXISTS IX_Orders_CancelledAt
ON Orders(CancelledAt);
";
                schema.ExecuteNonQuery();
            }

            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=16;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 17)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "Payments", "CashReceivedAmount", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "Payments", "CashAppliedAmount", "TEXT NOT NULL DEFAULT '0'");
            AddColumnIfMissing(c, tx, "Payments", "ChangeAmount", "TEXT NOT NULL DEFAULT '0'");

            using (var backfill = c.CreateCommand())
            {
                backfill.Transaction = tx;
                backfill.CommandText = @"
UPDATE Payments
SET CashReceivedAmount=CASE WHEN Method='Cash' THEN Amount ELSE '0' END,
    CashAppliedAmount=CASE WHEN Method='Cash' THEN Amount ELSE '0' END,
    ChangeAmount='0'
WHERE CashReceivedAmount='0' AND CashAppliedAmount='0' AND ChangeAmount='0';
";
                backfill.ExecuteNonQuery();
            }

            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=17;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 18)
        {
            using var tx = c.BeginTransaction();

            AddColumnIfMissing(c, tx, "Shifts", "OpeningCashAmount", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "ExpiresAt", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "WarningSentAt", "TEXT");
            AddColumnIfMissing(c, tx, "Payments", "ShiftId", "INTEGER REFERENCES Shifts(Id)");
            AddColumnIfMissing(c, tx, "Refunds", "ShiftId", "INTEGER REFERENCES Shifts(Id)");

            using (var schema = c.CreateCommand())
            {
                schema.Transaction = tx;
                schema.CommandText = @"
CREATE TABLE IF NOT EXISTS FiscalOperations(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    FiscalOperationKey TEXT NOT NULL UNIQUE,
    RootOperationKey TEXT NOT NULL,
    OperationType TEXT NOT NULL CHECK(OperationType IN ('Payment','PaymentPrepayment','PaymentBalance','MixedPayment','Refund','MixedRefund','Correction')),
    Version INTEGER NOT NULL DEFAULT 1,
    SupersedesOperationId INTEGER REFERENCES FiscalOperations(Id),
    SupersededByOperationId INTEGER REFERENCES FiscalOperations(Id),
    OrderId INTEGER REFERENCES Orders(Id),
    PaymentId INTEGER REFERENCES Payments(Id),
    RefundId INTEGER REFERENCES Refunds(Id),
    BatchKey TEXT,
    ShiftId INTEGER REFERENCES Shifts(Id),
    CreatedByUserId INTEGER NOT NULL REFERENCES Users(Id),
    Amount TEXT NOT NULL,
    SnapshotPayload TEXT NOT NULL,
    SnapshotHash TEXT NOT NULL,
    Status TEXT NOT NULL CHECK(Status IN ('Created','Sending','AwaitingResult','Unknown','Confirmed','Rejected','ManualReview','ManuallyConfirmed','VoidedByRollback','Superseded')),
    ErrorCode TEXT,
    ErrorMessage TEXT,
    CreatedAt TEXT NOT NULL,
    LastAttemptAt TEXT,
    ConfirmedAt TEXT,
    IsImmutable INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE IF NOT EXISTS FiscalOperationAttempts(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    FiscalOperationId INTEGER NOT NULL REFERENCES FiscalOperations(Id) ON DELETE CASCADE,
    AttemptNumber INTEGER NOT NULL,
    SnapshotHash TEXT NOT NULL,
    StatusBefore TEXT NOT NULL,
    StatusAfter TEXT NOT NULL,
    ErrorCode TEXT,
    ErrorMessage TEXT,
    StartedAt TEXT NOT NULL,
    FinishedAt TEXT,
    UNIQUE(FiscalOperationId,AttemptNumber)
);
CREATE TABLE IF NOT EXISTS FiscalDocuments(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    FiscalOperationId INTEGER NOT NULL REFERENCES FiscalOperations(Id) ON DELETE CASCADE,
    FiscalDocumentNumber TEXT,
    FiscalSign TEXT,
    ReceiptNumber TEXT,
    ShiftNumber TEXT,
    RegisteredAt TEXT,
    DocumentData TEXT,
    DocumentHash TEXT,
    Status TEXT NOT NULL CHECK(Status IN ('Confirmed','ManuallyConfirmed')),
    UNIQUE(FiscalOperationId)
);
CREATE TABLE IF NOT EXISTS FiscalManualConfirmations(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    FiscalOperationId INTEGER NOT NULL UNIQUE REFERENCES FiscalOperations(Id) ON DELETE CASCADE,
    AdministratorUserId INTEGER NOT NULL REFERENCES Users(Id),
    ConfirmedAt TEXT NOT NULL,
    Basis TEXT NOT NULL,
    FiscalDocumentNumber TEXT NOT NULL,
    FiscalSign TEXT NOT NULL,
    ReceiptNumber TEXT NOT NULL,
    Amount TEXT NOT NULL,
    PaymentMethod TEXT NOT NULL,
    ShiftNumber TEXT,
    Comment TEXT,
    Source TEXT NOT NULL,
    SnapshotHash TEXT NOT NULL,
    CreatedAt TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS FiscalOperationPayments(
    FiscalOperationId INTEGER NOT NULL REFERENCES FiscalOperations(Id) ON DELETE CASCADE,
    PaymentId INTEGER NOT NULL REFERENCES Payments(Id) ON DELETE CASCADE,
    PRIMARY KEY(FiscalOperationId,PaymentId)
);
CREATE TABLE IF NOT EXISTS FinancialOperations(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    OperationKey TEXT NOT NULL UNIQUE,
    BatchKey TEXT,
    OperationType TEXT NOT NULL,
    OrderId INTEGER NOT NULL REFERENCES Orders(Id),
    ShiftId INTEGER REFERENCES Shifts(Id),
    CreatedByUserId INTEGER NOT NULL REFERENCES Users(Id),
    Amount TEXT NOT NULL,
    Status TEXT NOT NULL CHECK(Status IN ('Created','FiscalPending','Registered','Rejected','Unknown','ManualReview','ManuallyConfirmed','CancelledBeforeFiscal','RollbackRequired','Superseded')),
    CreatedAt TEXT NOT NULL,
    CompletedAt TEXT
);
CREATE INDEX IF NOT EXISTS IX_Payments_Shift ON Payments(ShiftId,CreatedAt);
CREATE INDEX IF NOT EXISTS IX_Refunds_Shift ON Refunds(ShiftId,CreatedAt);
CREATE INDEX IF NOT EXISTS IX_FiscalOperations_Status ON FiscalOperations(Status,CreatedAt);
CREATE INDEX IF NOT EXISTS IX_FiscalOperations_Shift ON FiscalOperations(ShiftId,CreatedAt);
CREATE INDEX IF NOT EXISTS IX_FiscalOperations_Order ON FiscalOperations(OrderId,CreatedAt);
CREATE INDEX IF NOT EXISTS IX_FinancialOperations_Status ON FinancialOperations(Status,CreatedAt);
CREATE INDEX IF NOT EXISTS IX_FinancialOperations_Order ON FinancialOperations(OrderId,CreatedAt);
";
                schema.ExecuteNonQuery();
            }

            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=18;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 19)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "Shifts", "ExpectedCashAmount", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "CountedCashAmount", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "CashVarianceAmount", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "WarningDisplayedAt", "TEXT");
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=19;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 20)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "FiscalOperations", "ProviderName", "TEXT");
            AddColumnIfMissing(c, tx, "FiscalOperations", "IsTestProvider", "INTEGER");
            AddColumnIfMissing(c, tx, "FiscalDocuments", "IsTestDocument", "INTEGER NOT NULL DEFAULT 0");
            AddColumnIfMissing(c, tx, "FiscalOperationAttempts", "RequestPayload", "TEXT");
            AddColumnIfMissing(c, tx, "FiscalOperationAttempts", "ProviderResponsePayload", "TEXT");
            AddColumnIfMissing(c, tx, "FiscalOperationAttempts", "DocumentData", "TEXT");
            using (var schema = c.CreateCommand())
            {
                schema.Transaction = tx;
                schema.CommandText = @"
CREATE TRIGGER IF NOT EXISTS TR_FiscalOperations_ImmutableSnapshot
BEFORE UPDATE OF SnapshotPayload,SnapshotHash,IsImmutable ON FiscalOperations
WHEN OLD.IsImmutable=1 AND (NEW.SnapshotPayload<>OLD.SnapshotPayload OR NEW.SnapshotHash<>OLD.SnapshotHash OR NEW.IsImmutable<>OLD.IsImmutable)
BEGIN SELECT RAISE(ABORT,'Fiscal operation snapshots are immutable.'); END;
CREATE TRIGGER IF NOT EXISTS TR_FiscalOperations_NoDelete
BEFORE DELETE ON FiscalOperations
BEGIN SELECT RAISE(ABORT,'Fiscal operations are audit records and cannot be deleted.'); END;
CREATE TRIGGER IF NOT EXISTS TR_FiscalDocuments_NoUpdate
BEFORE UPDATE ON FiscalDocuments
BEGIN SELECT RAISE(ABORT,'Fiscal documents are immutable.'); END;
CREATE TRIGGER IF NOT EXISTS TR_FiscalDocuments_NoDelete
BEFORE DELETE ON FiscalDocuments
BEGIN SELECT RAISE(ABORT,'Fiscal documents are audit records and cannot be deleted.'); END;
CREATE TRIGGER IF NOT EXISTS TR_FiscalOperationAttempts_NoDelete
BEFORE DELETE ON FiscalOperationAttempts
BEGIN SELECT RAISE(ABORT,'Fiscal operation attempts are audit records and cannot be deleted.'); END;
CREATE TRIGGER IF NOT EXISTS TR_FiscalOperationAttempts_NoUpdateAfterFinish
BEFORE UPDATE ON FiscalOperationAttempts
WHEN OLD.FinishedAt IS NOT NULL
BEGIN SELECT RAISE(ABORT,'Finished fiscal operation attempts are immutable.'); END;
CREATE TRIGGER IF NOT EXISTS TR_FiscalManualConfirmations_NoUpdate
BEFORE UPDATE ON FiscalManualConfirmations
BEGIN SELECT RAISE(ABORT,'Manual fiscal confirmations are immutable.'); END;
CREATE TRIGGER IF NOT EXISTS TR_FiscalManualConfirmations_NoDelete
BEFORE DELETE ON FiscalManualConfirmations
BEGIN SELECT RAISE(ABORT,'Manual fiscal confirmations are audit records and cannot be deleted.'); END;
";
                schema.ExecuteNonQuery();
            }
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=20;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 21)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "Shifts", "FiscalProviderName", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "FiscalDeviceIdentity", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "FiscalShiftNumber", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "FiscalOpenDocumentNumber", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "FiscalOpenSign", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "FiscalOpenedAt", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "FiscalCloseDocumentNumber", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "FiscalCloseSign", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "FiscalClosedAt", "TEXT");
            AddColumnIfMissing(c, tx, "Shifts", "FiscalSyncStatus", "TEXT NOT NULL DEFAULT 'NotLinked'");
            using var indexes = c.CreateCommand();
            indexes.Transaction = tx;
            indexes.CommandText = @"CREATE INDEX IF NOT EXISTS IX_Shifts_FiscalIdentity
ON Shifts(FiscalDeviceIdentity,FiscalShiftNumber);";
            indexes.ExecuteNonQuery();
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=21;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }

        if (version < 22)
        {
            using var tx = c.BeginTransaction();
            AddColumnIfMissing(c, tx, "Orders", "ShiftId", "INTEGER REFERENCES Shifts(Id)");
            using (var backfill = c.CreateCommand())
            {
                backfill.Transaction = tx;
                backfill.CommandText = @"UPDATE Orders
SET ShiftId = (
    SELECT s.Id FROM Shifts s
    WHERE datetime(Orders.CreatedAt) >= datetime(s.OpenedAt)
      AND (s.ClosedAt IS NULL OR datetime(Orders.CreatedAt) <= datetime(s.ClosedAt))
    ORDER BY s.Id DESC LIMIT 1
)
WHERE ShiftId IS NULL;";
                backfill.ExecuteNonQuery();
            }
            using var indexes = c.CreateCommand();
            indexes.Transaction = tx;
            indexes.CommandText = "CREATE INDEX IF NOT EXISTS IX_Orders_Shift ON Orders(ShiftId,IsCancelled);";
            indexes.ExecuteNonQuery();
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=22;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
        if (version < 23)
        {
            using var tx = c.BeginTransaction();
            using var schema = c.CreateCommand();
            schema.Transaction = tx;
            schema.CommandText = @"
CREATE TABLE IF NOT EXISTS PaymentCommitments(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    OrderId INTEGER NOT NULL REFERENCES Orders(Id) ON DELETE CASCADE,
    Amount TEXT NOT NULL,
    CreatedAt TEXT NOT NULL,
    CreatedByUserId INTEGER NOT NULL REFERENCES Users(Id),
    CommitmentKey TEXT NOT NULL UNIQUE);
CREATE INDEX IF NOT EXISTS IX_PaymentCommitments_Order
ON PaymentCommitments(OrderId,CreatedAt,Id);
";
            schema.ExecuteNonQuery();
            using var setVersion = c.CreateCommand();
            setVersion.Transaction = tx;
            setVersion.CommandText = "PRAGMA user_version=23;";
            setVersion.ExecuteNonQuery();
            tx.Commit();
        }
    }


    private static void AddColumnIfMissing(SqliteConnection connection, SqliteTransaction tx,
        string table, string column, string definition)
    {
        using var check = connection.CreateCommand();
        check.Transaction = tx;
        check.CommandText = $"PRAGMA table_info({table});";
        using var reader = check.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return;
        reader.Close();
        using var alter = connection.CreateCommand();
        alter.Transaction = tx;
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        alter.ExecuteNonQuery();
    }
}