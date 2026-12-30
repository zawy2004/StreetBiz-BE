# Contract Lifecycle in Domain Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Đưa toàn bộ luật chuyển trạng thái hợp đồng thuê ô vào `StreetBiz.Domain`, để mọi thao tác ghi `contract_status` đi qua một nơi duy nhất.

**Architecture:** Domain có một class tĩnh thuần, `ContractLifecycle`, chứa bảng chuyển trạng thái và không phụ thuộc gì. Infrastructure có một extension method là nơi duy nhất được gán `contract_status`; nó hỏi Domain rồi ném `ConflictException` nếu không hợp lệ. Model scaffold, schema và API giữ nguyên.

**Tech Stack:** .NET 8, C# 12, EF Core 8, MediatR, xUnit, FluentAssertions, SQLite in-memory cho test.

**Spec:** Không có file riêng; mục "Luật nghiệp vụ" dưới đây là spec, rút ra từ code hiện tại.

## Luật nghiệp vụ

| Hành động | Từ trạng thái | Sang | Đang nằm ở |
|---|---|---|---|
| (tạo mới) | – | `ACTIVE` | `WardComplianceService.cs:1174` |
| `Suspend` | `ACTIVE`, `SUSPENDED` | `SUSPENDED` | `WardComplianceService.cs:2105` |
| `Reinstate` | `SUSPENDED`, `ACTIVE` | `ACTIVE` | `WardComplianceService.cs:2118` |
| `Cancel` | `ACTIVE` | `CANCELLED` | `RentalContractRepository.cs:213` |
| `Expire` | `ACTIVE`, `SUSPENDED` | `EXPIRED` | `RentalContractRepository.cs:282` |
| `Revoke` | `ACTIVE`, `SUSPENDED` | `REVOKED` | `PermitRevocationService.cs:133` |
| `AnnulRevocation` | `REVOKED` | `ACTIVE` | `PermitRevocationService.cs:344` |

- Mọi tổ hợp khác đều không hợp lệ. `EXPIRED` và `CANCELLED` là trạng thái cuối.
- `Suspend` khi đang `SUSPENDED` và `Reinstate` khi đang `ACTIVE` được giữ lại, vì code hiện tại cho phép khi trạng thái giấy phép và hợp đồng lệch nhau.
- Điều kiện cần dữ liệu khác (nợ phí, ngày kết thúc, ô đã có người thuê, thẩm quyền) **không** thuộc bảng này và ở nguyên chỗ cũ.

### Lỗi hiện có sẽ được sửa

`PermitSuspensionExpirySweeper` gỡ mọi đình chỉ quá hạn mà không xem trạng thái hợp đồng. Hợp đồng hết hạn trong lúc bị đình chỉ có trạng thái `EXPIRED`, nhưng giấy phép vẫn là `SUSPENDED`. Khi hết hạn đình chỉ, job đưa hợp đồng **từ `EXPIRED` về `ACTIVE`** và báo cho hộ kinh doanh rằng giấy phép có hiệu lực trở lại. Lỗi này được xác định bằng đọc code; test ở Task 3 sẽ tái hiện.

## Global Constraints

- Không đổi schema, không thêm migration, không sửa file trong `ScaffoldedModels/`.
- Không đổi route, DTO, giá trị chuỗi trạng thái hay thông báo lỗi hiện có.
- `StreetBiz.Domain` không được có package hay project reference.
- Không chạy script schema hoặc `setup-local-db.ps1 -Recreate` trên `StreetBizDB`; đây là database dùng chung.
- Query EF vẫn so sánh bằng hằng số, vì EF không dịch được lời gọi `ContractLifecycle` sang SQL.
- Thông báo cho người dùng bằng tiếng Việt; tên code, commit và PR bằng tiếng Anh.
- Commit không có dòng `Co-Authored-By`; PR mở vào `develop`, không có dòng "Generated with Claude Code".

## Review Focus

1. Hợp đồng hết hạn trong lúc bị đình chỉ: vẫn `EXPIRED`, không có thông báo "có hiệu lực trở lại" (Task 3).
2. Một lần quét có cả hợp đồng đã hết hạn và hợp đồng hợp lệ: hợp đồng hợp lệ vẫn được gỡ đình chỉ (Task 3).
3. Phường thu hồi trong lúc người bán đang trả ô: lệnh trả ô bị từ chối 409, `REVOKED` không bị ghi đè, ô và kỳ phí không đổi (Task 2).
4. Trạng thái lạ, rỗng hoặc sai chữ hoa/thường: bị từ chối (Task 1).
5. Code mới gán thẳng `contract_status`: test chặn báo lỗi kèm tên file (Task 4).

## File Structure

| File | Vai trò |
|---|---|
| Tạo `src/StreetBiz.Domain/RentalContracts/ContractLifecycle.cs` | Hằng trạng thái, enum hành động, bảng chuyển |
| Tạo `src/StreetBiz.Infrastructure/Persistence/RentalContractTransitions.cs` | Nơi duy nhất gán `contract_status` |
| Sửa `src/StreetBiz.Application/Common/Security/SlotConstants.cs` | `ContractStatuses` trỏ về hằng của Domain |
| Sửa `CancelContractCommand.cs`, `RentalContractRepository.cs`, `PermitRevocationService.cs`, `WardComplianceService.cs`, `PermitSuspensionExpiry.cs` | Dùng luật từ Domain |
| Sửa `docs/architecture.md` | Mô tả lớp Domain mới |

## Chuẩn bị

- [ ] Tạo nhánh từ `develop` mới nhất:

```bash
git fetch origin develop
git switch -c refactor/contract-lifecycle-domain origin/develop
```

- [ ] Lấy mốc trước khi sửa: `dotnet build StreetBiz.Backend.sln -c Release`, rồi `dotnet test StreetBiz.Backend.sln -c Release --no-build`. Ghi lại số test pass. Nếu có test đang fail sẵn, dừng và báo lại.

---

### Task 1: Bảng chuyển trạng thái trong Domain

**Files:**
- Create: `src/StreetBiz.Domain/RentalContracts/ContractLifecycle.cs`
- Modify: `src/StreetBiz.Application/Common/Security/SlotConstants.cs:131-138`
- Test: `tests/StreetBiz.Domain.Tests/ContractLifecycleTests.cs`

**Interfaces:**
- Produces, namespace `StreetBiz.Domain.RentalContracts`:
  - `static class ContractStatus` với `const string Active, Expired, Cancelled, Suspended, Revoked`
  - `enum ContractAction { Suspend, Reinstate, Cancel, Expire, Revoke, AnnulRevocation }`
  - `static class ContractLifecycle` với `const string Initial`, `string? Next(string current, ContractAction action)` (null nếu không hợp lệ) và `bool CanApply(string current, ContractAction action)`

- [ ] **Step 1: Viết test fail.** Test duyệt đủ 5 trạng thái × 6 hành động, nên mọi ô ngoài bảng cũng được kiểm tra.

```csharp
using FluentAssertions;
using StreetBiz.Domain.RentalContracts;

namespace StreetBiz.Domain.Tests;

public sealed class ContractLifecycleTests
{
    private static readonly Dictionary<(string From, ContractAction Action), string> Allowed = new()
    {
        [("ACTIVE", ContractAction.Suspend)] = "SUSPENDED",
        [("SUSPENDED", ContractAction.Suspend)] = "SUSPENDED",
        [("SUSPENDED", ContractAction.Reinstate)] = "ACTIVE",
        [("ACTIVE", ContractAction.Reinstate)] = "ACTIVE",
        [("ACTIVE", ContractAction.Cancel)] = "CANCELLED",
        [("ACTIVE", ContractAction.Expire)] = "EXPIRED",
        [("SUSPENDED", ContractAction.Expire)] = "EXPIRED",
        [("ACTIVE", ContractAction.Revoke)] = "REVOKED",
        [("SUSPENDED", ContractAction.Revoke)] = "REVOKED",
        [("REVOKED", ContractAction.AnnulRevocation)] = "ACTIVE",
    };

    public static TheoryData<string, ContractAction> EveryCombination()
    {
        var data = new TheoryData<string, ContractAction>();
        foreach (var status in new[] { "ACTIVE", "EXPIRED", "CANCELLED", "SUSPENDED", "REVOKED" })
        {
            foreach (var action in Enum.GetValues<ContractAction>())
            {
                data.Add(status, action);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryCombination))]
    public void Only_the_listed_transitions_are_allowed(string from, ContractAction action)
    {
        var expected = Allowed.GetValueOrDefault((from, action));

        ContractLifecycle.Next(from, action).Should().Be(expected);
        ContractLifecycle.CanApply(from, action).Should().Be(expected is not null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("active")]
    [InlineData("UNKNOWN")]
    public void An_unknown_status_allows_nothing(string status) =>
        Enum.GetValues<ContractAction>().Should().OnlyContain(a => !ContractLifecycle.CanApply(status, a));

    [Fact]
    public void A_new_contract_starts_active() => ContractLifecycle.Initial.Should().Be("ACTIVE");
}
```

- [ ] **Step 2: Chạy để thấy fail**

Run: `dotnet test tests/StreetBiz.Domain.Tests`
Expected: lỗi biên dịch, chưa có namespace `StreetBiz.Domain.RentalContracts`.

- [ ] **Step 3: Viết `ContractLifecycle.cs`** theo Interfaces. `Next` là một `switch` trên `(current, action)`, dùng hằng `ContractStatus`; nhánh mặc định trả `null`. Doc comment ghi rõ: các điều kiện cần dữ liệu khác nằm ở nơi gọi.

- [ ] **Step 4: Trỏ hằng cũ về Domain.** Giữ class `ContractStatuses` để không phải sửa các nơi đang dùng. `const` tham chiếu `const` nên EF và pattern matching vẫn hoạt động.

```csharp
public static class ContractStatuses
{
    public const string Active = ContractStatus.Active;
    public const string Expired = ContractStatus.Expired;
    public const string Cancelled = ContractStatus.Cancelled;
    public const string Suspended = ContractStatus.Suspended;
    public const string Revoked = ContractStatus.Revoked;
}
```

- [ ] **Step 5: Chạy lại**

Run: `dotnet test tests/StreetBiz.Domain.Tests` rồi `dotnet build StreetBiz.Backend.sln`
Expected: PASS, gồm cả test kiến trúc của Domain; build không lỗi.

- [ ] **Step 6: Commit**

```bash
git add src/StreetBiz.Domain src/StreetBiz.Application/Common/Security/SlotConstants.cs tests/StreetBiz.Domain.Tests
git commit -m "feat(domain): define the rental contract lifecycle"
```

---

### Task 2: Trả ô và hết hạn đi qua Domain

**Files:**
- Create: `src/StreetBiz.Infrastructure/Persistence/RentalContractTransitions.cs`
- Modify: `src/StreetBiz.Infrastructure/Persistence/Repositories/RentalContractRepository.cs:213,282`
- Modify: `src/StreetBiz.Application/Features/RentalContracts/CancelContract/CancelContractCommand.cs:39`
- Test: `tests/StreetBiz.Infrastructure.Tests/RentalLifecycleRepositoryTests.cs`

**Interfaces:**
- Consumes: `ContractLifecycle.Next`, `ContractLifecycle.CanApply`, `ContractAction` (Task 1)
- Produces, namespace `StreetBiz.Infrastructure.Persistence`: `public static void Apply(this RentalContract contract, ContractAction action)`. Gán trạng thái mới; nếu không hợp lệ thì ném `ConflictException` và không đổi gì.

- [ ] **Step 1: Viết test fail**, đặt trong `RentalContractRepositoryTests`, cạnh `Cancelling_an_unknown_contract_does_nothing`. File cần thêm `using StreetBiz.Application.Common.Exceptions;`:

```csharp
[Theory]
[InlineData(ContractStatuses.Revoked)]
[InlineData(ContractStatuses.Expired)]
[InlineData(ContractStatuses.Suspended)]
public async Task A_contract_no_longer_active_cannot_be_cancelled(string status)
{
    using var db = await CreateAsync();
    SeedSchedule(db, (new DateOnly(2026, 11, 1), DebtStatuses.FeeItemPending));
    var seeded = await db.Db.RentalContracts.Include(c => c.slot).SingleAsync(c => c.contract_id == ContractA);
    seeded.contract_status = status;
    var slotStatus = seeded.slot.slot_status;
    await db.Db.SaveChangesAsync();

    await Assert.ThrowsAsync<ConflictException>(() =>
        new RentalContractRepository(db.NewContext()).CancelAsync(ContractA, VendorA, "Trả ô", default));

    using var read = db.NewContext();
    var contract = await read.RentalContracts.Include(c => c.slot).SingleAsync(c => c.contract_id == ContractA);
    Assert.Equal(status, contract.contract_status);
    Assert.Null(contract.cancelled_at);
    Assert.Equal(slotStatus, contract.slot.slot_status);
    Assert.Equal(DebtStatuses.FeeItemPending, (await read.FeeScheduleItems.SingleAsync()).item_status);
}
```

- [ ] **Step 2: Chạy để thấy fail**

Run: `dotnet test tests/StreetBiz.Infrastructure.Tests --filter "FullyQualifiedName~A_contract_no_longer_active_cannot_be_cancelled"`
Expected: 3 FAIL, không có exception nào được ném.

- [ ] **Step 3: Viết `RentalContractTransitions.Apply`.** Thông báo của `ConflictException`: `"Trạng thái hợp đồng đã thay đổi nên không thực hiện được thao tác này. Vui lòng tải lại trang."`

- [ ] **Step 4: Thay hai phép gán trong repository** bằng `contract.Apply(ContractAction.Cancel)` và `contract.Apply(ContractAction.Expire)`. Trong `CancelAsync`, gọi `Apply` trước mọi thay đổi khác.

- [ ] **Step 5: Sửa handler.** Đổi điều kiện thành `!ContractLifecycle.CanApply(contract.ContractStatus, ContractAction.Cancel)`; vẫn ném `DomainRuleException(SideMessages.ContractNotActive)`.

- [ ] **Step 6: Chạy lại**

Run: `dotnet test tests/StreetBiz.Infrastructure.Tests --filter "FullyQualifiedName~ContractExpiryTests|FullyQualifiedName~RentalContractRepositoryTests"`
Run: `dotnet test tests/StreetBiz.Application.Tests --filter "FullyQualifiedName~RentalContractLifecycleHandlerTests"`
Expected: PASS, và số test chạy lớn hơn 0 ở cả hai lệnh.

- [ ] **Step 7: Commit**

```bash
git add src tests
git commit -m "refactor(contracts): cancel and expire through the domain lifecycle"
```

---

### Task 3: Đình chỉ, gỡ đình chỉ và sửa lỗi job

**Files:**
- Modify: `src/StreetBiz.Infrastructure/Services/WardComplianceService.cs:1174,2105,2118`
- Modify: `src/StreetBiz.Infrastructure/Services/PermitSuspensionExpiry.cs:37-43`
- Test: `tests/StreetBiz.Infrastructure.Tests/WardComplianceServiceTests.SanctionForms.cs`

**Interfaces:**
- Consumes: `RentalContract.Apply(ContractAction)` (Task 2), `ContractLifecycle.Initial` (Task 1)

- [ ] **Step 1: Viết test tái hiện lỗi**, đặt sau `A_suspension_is_lifted_the_day_after_its_last_day_and_no_sooner`:

```csharp
[Fact]
public async Task A_contract_that_expired_while_suspended_is_not_brought_back_by_the_sweep()
{
    using var f = await Fixture.Create();
    await SeedPermit(f, 905, 955);
    await SeedPermit(f, 906, 956, applicationId: 31);
    using (var seed = f.NewDb())
    {
        foreach (var (id, contractStatus) in new[] { (955L, ContractStatuses.Expired), (956L, ContractStatuses.Suspended) })
        {
            var permit = await seed.DigitalPermits.Include(p => p.contract).SingleAsync(p => p.permit_id == id);
            permit.permit_status = PermitStatuses.Suspended;
            permit.suspended_at = DateTime.UtcNow.AddMonths(-1);
            permit.suspension_reason = "Theo quyết định";
            permit.suspended_until = TodayVn.AddDays(-1);
            permit.contract.contract_status = contractStatus;
        }

        await seed.SaveChangesAsync();
    }

    using (var db = f.NewDb())
    {
        Assert.Equal(1, await new PermitSuspensionExpirySweeper(db, TimeProvider.System).SweepAsync(default));
    }

    using var read = f.NewDb();
    var permits = await read.DigitalPermits.Include(p => p.contract).OrderBy(p => p.permit_id).ToListAsync();
    Assert.Equal(
        new[] { (PermitStatuses.Suspended, ContractStatuses.Expired), (PermitStatuses.Active, ContractStatuses.Active) },
        permits.Select(p => (p.permit_status, p.contract.contract_status)).ToArray());
    var notice = await read.Notifications.SingleAsync(n => n.notification_type == "PERMIT_REINSTATED");
    Assert.Equal(956L, notice.related_entity_id);
}
```

- [ ] **Step 2: Chạy để thấy fail**

Run: `dotnet test tests/StreetBiz.Infrastructure.Tests --filter "FullyQualifiedName~A_contract_that_expired_while_suspended"`
Expected: FAIL, `Expected: 1, Actual: 2`. Đây là bằng chứng lỗi có thật. Nếu test pass ngay, dừng và xem lại nhận định.

- [ ] **Step 3: Sửa job.** Thêm vào `Where`: hợp đồng phải là `ACTIVE` hoặc `SUSPENDED`. Lọc ngay ở query để một hợp đồng đã kết thúc không làm `Apply` ném lỗi và chặn cả lượt quét.

- [ ] **Step 4: Thay các phép gán trong `WardComplianceService`.** `SuspendPermit` gọi `permit.contract.Apply(ContractAction.Suspend)` và `LiftSuspension` gọi `Apply(ContractAction.Reinstate)`, đều đặt ở dòng đầu. Chỗ tạo hợp đồng dùng `contract_status = ContractLifecycle.Initial`. Giữ nguyên các kiểm tra và thông báo có sẵn.

- [ ] **Step 5: Chạy lại**

Run: `dotnet test tests/StreetBiz.Infrastructure.Tests --filter "FullyQualifiedName~WardComplianceServiceTests"`
Expected: PASS.

- [ ] **Step 6: Commit**

```bash
git add src tests
git commit -m "fix(permits): keep an expired contract closed when its suspension ends"
```

---

### Task 4: Thu hồi, hủy thu hồi và test chặn

**Files:**
- Modify: `src/StreetBiz.Infrastructure/Services/PermitRevocationService.cs:47,123,133,344`
- Create: `tests/StreetBiz.Infrastructure.Tests/ContractStatusWriteGuardTests.cs`
- Modify: `docs/architecture.md` (mục "Domain")

**Interfaces:**
- Consumes: `RentalContract.Apply(ContractAction)` (Task 2), `ContractLifecycle.CanApply` (Task 1)

- [ ] **Step 1: Viết test chặn fail**

```csharp
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>contract_status changes only through RentalContractTransitions, which asks the Domain.</summary>
public sealed partial class ContractStatusWriteGuardTests
{
    [Fact]
    public void Only_the_transition_helper_assigns_a_contract_status()
    {
        var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src"));
        var writers = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Where(path => StatusWrite().IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetFileName(path)!)
            .ToArray();

        Assert.Equal(["RentalContractTransitions.cs"], writers);
    }

    // An assignment, or an ExecuteUpdate; not ==, != or an object initializer.
    [GeneratedRegex(@"\.contract_status\s*=(?![=>])|SetProperty\([^,]*contract_status")]
    private static partial Regex StatusWrite();

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
```

- [ ] **Step 2: Chạy để thấy fail**

Run: `dotnet test tests/StreetBiz.Infrastructure.Tests --filter "FullyQualifiedName~ContractStatusWriteGuardTests"`
Expected: FAIL, danh sách có thêm `PermitRevocationService.cs`. Nếu có file khác, chuyển file đó sang `Apply` trong task này.

- [ ] **Step 3: Sửa `PermitRevocationService`**
  - Dòng 47 và 123: thay `is not (Active or Suspended)` bằng `!ContractLifecycle.CanApply(..., ContractAction.Revoke)`. Giữ nguyên thông báo và các điều kiện đi cùng.
  - Dòng 133: `contract.Apply(ContractAction.Revoke)`.
  - Dòng 344: `contract.Apply(ContractAction.AnnulRevocation)`, đặt đầu nhánh `restore`.

- [ ] **Step 4: Chạy lại**

Run: `dotnet test tests/StreetBiz.Infrastructure.Tests --filter "FullyQualifiedName~ContractStatusWriteGuardTests|FullyQualifiedName~WardComplianceServiceTests"`
Expected: PASS, gồm các test thu hồi và hủy thu hồi có sẵn trong `WardComplianceServiceTests.Complaints.cs`.

- [ ] **Step 5: Cập nhật `docs/architecture.md`.** Thay câu "The current foundation contains no business behavior." bằng:

```markdown
`RentalContracts/ContractLifecycle` holds the rental contract's status transitions as pure
functions. Infrastructure changes `contract_status` only through `RentalContractTransitions.Apply`,
which asks it first; `ContractStatusWriteGuardTests` enforces this. Rules that need other data
(debt, dates, slot occupancy, authority) stay with the use case.
```

- [ ] **Step 6: Kiểm tra toàn bộ**

Build một lần, rồi chạy bốn project test song song:

```bash
dotnet build StreetBiz.Backend.sln -c Release
pids=()
for p in Domain Application Infrastructure API; do
  dotnet test tests/StreetBiz.$p.Tests -c Release --no-build > "$TEMP/streetbiz-$p.log" 2>&1 & pids+=($!)
done
failed=0; for pid in "${pids[@]}"; do wait "$pid" || failed=1; done
tail -n 3 "$TEMP"/streetbiz-*.log; echo "failed=$failed"
```

Expected: `failed=0`; tổng số test bằng mốc ban đầu cộng các test mới.

- [ ] **Step 7: Commit**

```bash
git add src tests docs/architecture.md docs/superpowers/plans/2026-12-30-contract-lifecycle-domain.md
git commit -m "refactor(contracts): revoke through the domain lifecycle and guard status writes"
```

---

## Ngoài phạm vi

- Trạng thái của đơn thuê, gia hạn, giấy phép và chuyển nhượng. Có thể làm sau theo cùng mẫu.
- Tách `WardComplianceService`.
- Khóa lạc quan. `Apply` kiểm tra trạng thái vừa đọc từ database, nên thu hẹp khoảng hở của Review Focus 3 nhưng không loại bỏ hoàn toàn trường hợp hai transaction ghi cùng lúc.
- Sửa dữ liệu cũ. Hợp đồng từng bị job đưa về `ACTIVE` sai sẽ được job hết hạn đóng lại, trừ khi còn yêu cầu gia hạn đang mở.

## Hoàn tác

Không có thay đổi database, nên chỉ cần revert PR và deploy lại bản trước.

## Bổ sung khi thực hiện

`LiftSuspension` còn được gọi khi hủy quyết định xử phạt (`SanctionRecords.LiftSuspensionImposedByAsync`),
nơi kế hoạch ban đầu bỏ sót. Nếu hợp đồng đã kết thúc trong lúc đình chỉ, giấy phép vẫn được gỡ đình chỉ,
hợp đồng giữ nguyên trạng thái kết thúc, và việc hủy phạt không bị chặn. Test:
`Annulling_a_decision_lifts_its_suspension_but_an_ended_contract_stays_ended`.

Sau review, job hết hạn đình chỉ (Task 3) cũng gỡ đình chỉ giấy phép của hợp đồng đã kết thúc, không gửi thông báo
và không đổi trạng thái hợp đồng. Nếu lọc bỏ như Task 3 mô tả, giấy phép sẽ hiện "đang đình chỉ" mãi thay vì "hết hạn".
