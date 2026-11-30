using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EntityDB.Migrations
{
    /// <inheritdoc />
    public partial class QuickAccessPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "QuickAccessItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CategoryKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    NameKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IconKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ColorHex = table.Column<string>(type: "char(7)", maxLength: 7, nullable: false),
                    FormKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PermissionKey = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuickAccessItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UserQuickAccess",
                columns: table => new
                {
                    UserId = table.Column<int>(type: "int", nullable: false),
                    ItemId = table.Column<int>(type: "int", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserQuickAccess", x => new { x.UserId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_UserQuickAccess_QuickAccessItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "QuickAccessItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UserQuickAccess_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuickAccessItems_FormKey",
                table: "QuickAccessItems",
                column: "FormKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserQuickAccess_ItemId",
                table: "UserQuickAccess",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_UserQuickAccess_UserId_SortOrder",
                table: "UserQuickAccess",
                columns: new[] { "UserId", "SortOrder" });

            migrationBuilder.Sql("""
                SET IDENTITY_INSERT dbo.QuickAccessItems ON;
                INSERT INTO dbo.QuickAccessItems
                    (Id, CategoryKey, NameKey, IconKey, ColorHex, FormKey, PermissionKey, SortOrder)
                VALUES
                    (1,  'home',         'home',             'home',     '#27245F', 'home',             NULL,                  0),
                    (2,  'stock',        'products',         'box',      '#FFA800', 'products',         'Products.Manage',     1),
                    (3,  'stock',        'groups',           'box',      '#FFA800', 'groups',           'Products.Manage',     2),
                    (4,  'stock',        'companies',        'box',      '#FFA800', 'companies',        'Products.Manage',     3),
                    (5,  'stock',        'warehouses',       'box',      '#FFA800', 'warehouses',       'Warehouses.Manage',   4),
                    (6,  'stock',        'stock-in',         'box',      '#FFA800', 'stock-in',         'Stock.Post',          5),
                    (7,  'stock',        'stock-out',        'box',      '#FFA800', 'stock-out',        'Stock.Post',          6),
                    (8,  'stock',        'transfer',         'box',      '#FFA800', 'transfer',         'Stock.Post',          7),
                    (9,  'stock',        'damage',           'box',      '#FFA800', 'damage',           'Stock.Post',          8),
                    (10, 'stock',        'adjustment',       'box',      '#FFA800', 'adjustment',       'Stock.Post',          9),
                    (11, 'stock',        'opening-stock',    'box',      '#FFA800', 'opening-stock',    'Stock.Post',          10),
                    (12, 'stock',        'stock-log',        'box',      '#FFA800', 'stock-log',        'Reports.View',        11),
                    (13, 'sales',        'sale',             'cart',     '#12A06C', 'sale',             'Sales.Post',          12),
                    (14, 'sales',        'cashier',          'cart',     '#12A06C', 'cashier',          'Sales.Post',          13),
                    (15, 'sales',        'sale-return',      'cart',     '#12A06C', 'sale-return',      'Sales.Post',          14),
                    (16, 'sales',        'quotation',        'cart',     '#12A06C', 'quotation',        'Sales.Post',          15),
                    (17, 'sales',        'sales-log',        'cart',     '#12A06C', 'sales-log',        'Reports.View',        16),
                    (18, 'purchases',    'purchase',         'truck',    '#3B46F2', 'purchase',         'Purchases.Post',      17),
                    (19, 'purchases',    'purchase-return',  'truck',    '#3B46F2', 'purchase-return',  'Purchases.Post',      18),
                    (20, 'purchases',    'purchases-log',    'truck',    '#3B46F2', 'purchases-log',    'Reports.View',        19),
                    (21, 'installments', 'plan',             'calendar', '#12A8A0', 'plan',             'Installments.Manage', 20),
                    (22, 'installments', 'plan-pay',         'calendar', '#12A8A0', 'plan-pay',         'Receipt.Post',        21),
                    (23, 'installments', 'plan-due',         'calendar', '#12A8A0', 'plan-due',         'Installments.Manage', 22),
                    (24, 'vouchers',     'receipt',          'receipt',  '#27245F', 'receipt',          'Receipt.Post',        23),
                    (25, 'vouchers',     'payment',          'receipt',  '#27245F', 'payment',          'Vouchers.Post',       24),
                    (26, 'vouchers',     'expense',          'receipt',  '#27245F', 'expense',          'Vouchers.Post',       25),
                    (27, 'vouchers',     'account-opening',  'receipt',  '#27245F', 'account-opening',  'Vouchers.Post',       26),
                    (28, 'vouchers',     'vouchers-log',     'receipt',  '#27245F', 'vouchers-log',     'Reports.View',        27),
                    (29, 'accounts',     'customers',        'wallet',   '#12A8A0', 'customers',        'Accounts.Manage',     28),
                    (30, 'accounts',     'suppliers',        'wallet',   '#12A8A0', 'suppliers',        'Accounts.Manage',     29),
                    (31, 'accounts',     'cashboxes',        'wallet',   '#12A8A0', 'cashboxes',        'Accounts.Manage',     30),
                    (32, 'accounts',     'expenses',         'wallet',   '#12A8A0', 'expenses',         'Accounts.Manage',     31),
                    (33, 'accounts',     'system-accounts',  'wallet',   '#12A8A0', 'system-accounts',  'Accounts.Manage',     32),
                    (34, 'accounts',     'statement',        'wallet',   '#12A8A0', 'statement',        'Reports.View',        33),
                    (35, 'reports',      'rep-lists',        'chart',    '#F2455A', 'rep-lists',        'Reports.View',        34),
                    (36, 'reports',      'rep-profit',       'chart',    '#F2455A', 'rep-profit',       'CostProfit.View',     35),
                    (37, 'reports',      'rep-stock',        'chart',    '#F2455A', 'rep-stock',        'Reports.View',        36),
                    (38, 'reports',      'rep-accounts',     'chart',    '#F2455A', 'rep-accounts',     'Reports.View',        37),
                    (39, 'reports',      'rep-installments', 'chart',    '#F2455A', 'rep-installments', 'Installments.Manage', 38),
                    (40, 'admin',        'users',            'shield',   '#2D2D3A', 'users',            'Users.Manage',        39),
                    (41, 'admin',        'roles',            'shield',   '#2D2D3A', 'roles',            'Users.Manage',        40),
                    (42, 'admin',        'rates',            'shield',   '#2D2D3A', 'rates',            'Settings.Manage',     41),
                    (43, 'admin',        'settings',         'shield',   '#2D2D3A', 'settings',         NULL,                  42),
                    (44, 'admin',        'audit',            'shield',   '#2D2D3A', 'audit',            'Users.Manage',        43);
                SET IDENTITY_INSERT dbo.QuickAccessItems OFF;

                DECLARE @Defaults TABLE (FormKey nvarchar(100) NOT NULL, SortOrder int NOT NULL);
                INSERT INTO @Defaults (FormKey, SortOrder)
                VALUES ('products', 0), ('sale', 1), ('purchase', 2), ('receipt', 3);

                INSERT INTO dbo.UserQuickAccess (UserId, ItemId, SortOrder)
                SELECT u.Id, i.Id, d.SortOrder
                FROM dbo.Users AS u
                CROSS JOIN @Defaults AS d
                INNER JOIN dbo.QuickAccessItems AS i ON i.FormKey = d.FormKey;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserQuickAccess");

            migrationBuilder.DropTable(
                name: "QuickAccessItems");
        }
    }
}
