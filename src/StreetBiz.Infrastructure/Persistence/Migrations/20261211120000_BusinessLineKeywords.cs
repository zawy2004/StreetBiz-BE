using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StreetBiz.Infrastructure.Persistence.Migrations;

/// <summary>
/// BusinessLineCatalog.keywords: everyday words for each business line ("trà đá, cà phê" for 5630),
/// so the registration picker finds a line by the dish a vendor sells and shows them as examples.
/// Fills the words of the 14 catalogue codes where none are set yet. Guarded like the other
/// household migrations: a no-op on a database built from the current script, and re-runnable.
/// The UPDATE runs through EXEC so the batch compiles before the column exists.
/// </summary>
public partial class BusinessLineKeywords : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF COL_LENGTH(N'dbo.BusinessLineCatalog', N'keywords') IS NULL
                ALTER TABLE dbo.BusinessLineCatalog ADD keywords NVARCHAR(400) NULL;
            """);

        migrationBuilder.Sql("""
            EXEC(N'UPDATE c SET c.keywords = s.keywords
                FROM dbo.BusinessLineCatalog AS c
                JOIN (VALUES
                    (''1071'', N''làm bánh mì, bánh bao, bánh ngọt, bánh bông lan, bánh quy, lò bánh''),
                    (''1074'', N''làm bún, phở tươi, mì sợi, bánh canh sợi, hủ tiếu sợi, miến''),
                    (''1075'', N''món ăn làm sẵn, cơm hộp làm sẵn bán sỉ, đồ ăn đóng hộp, thực phẩm chế biến sẵn''),
                    (''1079'', N''nước mắm, tương ớt, nước chấm, mứt, ruốc, đồ khô tự làm''),
                    (''4711'', N''tạp hóa, cửa hàng tiện lợi, minimart, cửa hàng bách hóa''),
                    (''4721'', N''bán gạo, ngũ cốc, bột mì, đậu đỗ''),
                    (''4722'', N''bán thịt, cá, hải sản, rau củ, trái cây, hoa quả, trứng, sữa''),
                    (''4723'', N''bán bia, rượu, nước ngọt, nước suối, nước giải khát đóng chai''),
                    (''4724'', N''bán thuốc lá, thuốc lào''),
                    (''4781'', N''bán hàng rong, gánh hàng, xe đẩy trái cây, bán rau ở chợ, sạp chợ, bán dạo''),
                    (''5610'', N''quán ăn, quán cơm, cơm gà, phở, bún, bún bò, mì quảng, bánh mì, bánh xèo, bánh căn, hủ tiếu, xe đẩy đồ ăn, ăn vặt, bánh tráng nướng, ốc''),
                    (''5621'', N''nấu tiệc, nấu cỗ, đám cưới, tiệc lưu động, đãi tiệc''),
                    (''5629'', N''suất ăn công nghiệp, cơm văn phòng theo hợp đồng, căng tin, bếp ăn tập thể''),
                    (''5630'', N''trà đá, cà phê, cafe, nước mía, sinh tố, trà sữa, nước ép, chè, quán nước, quán bia, giải khát'')
                ) AS s(code, keywords) ON s.code = c.code
                WHERE c.keywords IS NULL;');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF COL_LENGTH(N'dbo.BusinessLineCatalog', N'keywords') IS NOT NULL
                ALTER TABLE dbo.BusinessLineCatalog DROP COLUMN keywords;
            """);
    }
}
