# payOS: paid straight to the payee

StreetBiz does **not** hold money. Each payee connects the receiving account of **its own** payOS
channel, and the payer's VietQR transfer lands in that account:

| What is paid | Who is paid | Where the money lands |
| --- | --- | --- |
| Rental fee (FEE-01) | the **ward** that owns the slot | the ward's payOS channel |
| Order | the **household** that owns the stall | the household's payOS channel |
| Fine (FEE-04) | the **State Treasury** | not through StreetBiz at all (see below) |

A household without a connected channel takes no online order ("Quán chưa nhận thanh toán
online"); a ward without one shows no online option for its fees. payOS is the only bank-transfer
provider; the MoMo and ZaloPay wallets stay, and are offered only where they are configured (or
both simulated in Development). `Payments:Momo:OrdersOnly` (and `Payments:ZaloPay:OrdersOnly`)
limits a wallet to customer orders: it is left out of a ward fee's payment options and a fee
checkout with it is refused. Production runs MoMo this way, against MoMo's test environment.

Why: collecting other people's money and passing it on needs a payment-intermediary licence
(Nghị định 52/2024) and makes StreetBiz the party that must refund. Paying straight to the payee
avoids both, and payOS confirms the payment automatically, so no one reconciles a bank statement.

## How a payment works

1. The payer picks **Chuyển khoản VietQR**. The screens read
   `GET /api/vendor/finance/fees/{id}/payment-options` (the ward) or
   `GET /api/orders/storefronts/{id}/payment-options` (the household); `PAYOS` is in the list,
   with the payee named, only when that payee's account is `ACTIVE`.
2. `POST .../checkout` with `"provider": "PAYOS"` creates a payOS payment link **with the payee's
   keys** (`POST /v2/payment-requests`). The response carries `bankTransfer`: the payee's bank
   account, the amount, `qrContent` (the VietQR, drawn by the web app) and `checkoutUrl` (payOS's
   hosted page). The link is stored on the transaction (`checkout_payload`), so a reload shows the
   same QR instead of opening a new link while it is still valid (`LinkLifetimeMinutes`).
3. The payer scans and pays. Two layers confirm it, both automatic:
   - **Webhook (layer 1).** payOS posts to `POST /api/payments/payos/callback/{token}`. The token
     is random and unique per account, so the URL says which channel it belongs to. The signature
     is checked with **that account's** checksum key.
   - **Reconciliation (layer 2).** The pay page polls the sync endpoints every 5 seconds and the
     hosted sweep (`FeeReminderHostedService`) asks payOS for the state of anything still open
     (`GET /v2/payment-requests/{orderCode}`), with the payee's keys. A lost webhook costs nothing.
4. Both go through the same `ProcessPaymentCallbackCommand` as every provider: the fee is PAID and
   invoiced, or the order is PLACED.

### The rule that keeps channels apart

Only the **payee's own channel** may settle its payment. A transaction records `payee_account_id`;
the webhook is verified with the keys of the account whose token is in the URL, and the callback is
**rejected** unless that account is the transaction's payee. A household cannot settle (or
"pay") the ward's fee, nor another household's order, even with a correctly signed webhook of
its own. A URL token that matches no account is answered `200 IGNORED` and recorded nowhere (payOS
calls the URL once while registering it, before the account exists).

### Codes

`orderCode` = `transactionId × 1000 + attempt` (attempt 1…999), so every payOS link is unique and a
retry never reuses a code; `provider_reference` is `PAYOS-{orderCode}`. payOS's own test webhook
uses a small order code (below 1000) and is ignored. The payment description is `SB{transactionId}`.

A second transfer for an already-paid payment is recorded `REJECTED` (surplus) and raised through
the payment alerts; it is never applied twice.

### What can go wrong with a bank transfer

| Case | Outcome | What happens |
| --- | --- | --- |
| Paid in full on the right channel | APPLIED | Paid and invoiced / order placed |
| payOS sends the same transfer again | DUPLICATE | Nothing (matched on the bank `reference`) |
| An unknown order code | UNMATCHED | Money is in the account but assigned to nothing |
| Wrong amount, or a webhook from another payee's channel | REJECTED | Not applied |
| A second transfer for something already paid, or money for a cancelled order | SURPLUS (stored as REJECTED) | Not applied; owed back by hand |
| Bad signature, or an unknown webhook token | REJECTED | Not applied |
| payOS's own test webhook (order code below 1000) | IGNORED | Acknowledged, not recorded |

Every row but APPLIED, DUPLICATE and IGNORED raises a payment alert. payOS refunds are bank
transfers made by hand by the payee.

## Payment alerts (Discord)

`IPaymentAlertNotifier` is told about every callback that could not be applied, for every
provider, about server errors while applying one, and about a payee channel whose keys stopped
working (`CHANNEL_ERROR`). `DiscordPaymentAlertNotifier` posts it to a Discord channel webhook as
one embed (provider, outcome, reason, payment code, amount, the provider's transfer id, StreetBiz
transaction, environment).

| Key | Meaning |
| --- | --- |
| `Alerts:DiscordWebhookUrl` | The channel webhook URL. Empty switches alerts off. It lets anyone post to the channel: keep it in user-secrets |
| `Alerts:DiscordMention` | Optional text before each alert, e.g. `<@&roleId>` or `@here` |

Delivery is best effort with a 5 second timeout; a failing Discord never fails a callback.

## Connecting an account

`/api/vendor/payout-account` (a household) and `/api/ward/payout-account` (a ward; any officer of
the ward manages the one shared account):

- `GET` — the account **masked** (bank, last digits of the account number, client id). Keys are
  never returned.
- `PUT {clientId, apiKey, checksumKey}` — connect, or replace the keys. payOS must accept them
  first (`422` otherwise, nothing saved). When `Payments:PayOs:PublicWebhookBaseUrl` is set, the
  webhook URL is registered with payOS (`POST /confirm-webhook`); without it only the keys are
  checked and payments are found by reconciliation.
- `POST .../check` — asks payOS again with the stored keys. Refused keys put the account in
  `ERROR`.
- `DELETE` — `DISABLED`: no new payments, but the **keys are kept** so a late webhook of an earlier
  payment still verifies.

When payOS answers `401` to a link or status request, the account turns `ERROR`, its owner is
notified, a `CHANNEL_ERROR` payment alert is sent (Discord) and `PAYOS` is no longer offered for
that payee until the keys are fixed.

Keys are stored encrypted (AES-256-GCM, `v1:` + base64 of nonce‖cipher‖tag) with
`Payments:PayOs:CredentialKey`. Never log them: `PayeeCredentials` masks itself in `ToString()`.

## Fines: paid to the State Treasury

A fine is State revenue (Luật Xử lý vi phạm hành chính, Điều 78: paid into the State Treasury
account named in the decision), so StreetBiz neither collects nor passes it on. There is no online
penalty checkout.

1. `GET /api/vendor/finance/penalties/{id}/treasury` — how to pay, and the latest receipt.
2. The household pays the Treasury, uploads the receipt (`POST /api/uploads/evidence`) and sends it:
   `POST /api/vendor/finance/penalties/{id}/receipts`. The ward's officers are notified. Only one
   receipt can wait at a time (`409`).
3. The ward lists them (`GET /api/ward/finance/penalty-receipts`), opens the file (an officer of the
   fine's ward may read it; nobody else may), and **accepts** (the fine is PAID with provider
   `TREASURY` and an invoice) or **rejects** with a reason.
   The ward's whole follow-up list is `GET /api/ward/finance/penalties/unpaid`: every unpaid fine of
   the ward, the longest overdue first, with days late and the 0,05%/day late amount as of today,
   the contract to open it from, and whether a receipt is waiting. It is a read only.
4. If the decision is annulled after payment, `POST /api/ward/finance/penalties/{id}/annul`: the
   fine becomes CANCELLED and its payment `REFUND_REQUIRED`. The Treasury, not StreetBiz, returns
   the money; the officer then records "Kho bạc đã hoàn" in the existing refunds list
   (`POST /api/ward/reports/refunds/{id}/mark-refunded`).

## Fines: who may relieve them, and checking the Treasury

A fine is State money, so the ward's officers cannot take it as cash. `POST /api/ward/finance/offline-payments`
refuses `PENALTY` targets (a validation error): a fine becomes PAID only when a Treasury receipt is accepted, or when a
Treasury statement confirms it (below).

- **Due date.** `Penalties.payment_due_date` is 10 days from the decision (Điều 73), or the longer time the
  decision gives. A receipt dated after it is shown with the late days and 0,05 % of the fine per day
  (Điều 78 khoản 3); StreetBiz only reports it, the Treasury collects it.
- **Reducing or waiving.** `POST /api/ward/finance/penalties/{id}/reduce` and `…/waive` need the number of a
  written decision and a reason, and only an officer whose `sanction_authority_title` is set (Chairman, Vice-Chairman or
  whoever they delegated) may call them (Điều 77: the person who imposed the fine). The amount before a reduction and the
  decision number stay on the fine (`amount_before_relief`, `relief_decision_number`). A fine with a receipt waiting cannot be reduced (`409`): handle the receipt first.
- **The Treasury account the decisions name.** `GET/PUT /api/ward/finance/treasury-account`
  (`AdministrativeUnits.treasury_*`); only an officer with sanction authority may change it, and every officer
  of the ward is notified. It is copied onto each new fine so a later change never rewrites an old decision.
- **Statement import.** `POST /api/ward/finance/treasury-statements` takes the Treasury's own list of collected
  fines (.xlsx; `GET …/template` downloads the layout). Each line is matched to a fine of the ward by the Treasury
  document number against the receipts, then by the decision number. A match accepts a waiting receipt
  (`RECEIPT_ACCEPTED`), confirms one already accepted (`RECEIPT_CONFIRMED`), or records a fine the household paid
  without sending a receipt (`PAID_WITHOUT_RECEIPT`). Lines that match nothing, or match with a different amount, are
  listed (`NOT_FOUND`, `AMOUNT_MISMATCH`) and change nothing. Tables: `TreasuryStatementImports`,
  `TreasuryStatementLines`; `PenaltyPaymentReceipts.treasury_line_id` / `treasury_checked_at`.

## Refunds of orders paid by payOS

An order paid by payOS landed in the household's own account, so StreetBiz cannot send the money back.
When such an order is rejected, cancelled or its complaint is resolved, a `RefundTransactions` row is created
`PENDING`; it is due three days after `requested_at` (`OrderRefundPolicy.DaysToRefund`), computed, not stored.

1. `GET /api/vendor/order-refunds` lists what the household owes (with the account the customer paid from, when payOS
   reported it, and the payment code to look for in the bank statement).
2. The household transfers the money by hand, then `POST /api/vendor/order-refunds/{id}/complete` with the bank
   reference (required), a receipt image (optional) and a note. The refund becomes `SUCCESS`; the customer is notified.
3. The customer sees it on the order (`GET /api/orders/{id}/refund`) and answers with
   `POST /api/orders/{id}/refund/answer` `{ received, note }` within seven days (`DaysToDispute`).
   "Received" settles it; "not received" reopens it (`PENDING`, three days again) and tells the household.
4. A refund past `due_at` pauses the stall: payment options for its orders return no payOS and the message says why
   (`CommerceRepository`, "hoàn tiền"), until the household records the transfer.

MoMo and ZaloPay refunds are unchanged (the sandbox providers); they are labelled "Thử nghiệm" on every screen that
offers them (`PaymentOptions.TestProviders`).

## Changing the ward's receiving account (four eyes)

The ward's payOS account receives rental fees, so changing it is not one officer's call. `PUT /api/ward/payout-account`
by an officer without sanction authority stores a `PayeeAccountChangeRequests` row (one pending per ward) and leaves
the current account in use. The Chairman / Vice-Chairman (never the officer who proposed it) compares the bank account
with the ward's own and calls `POST /api/ward/payout-account/requests/{id}/approve` or `…/reject` (a reason is required).
An approver changing it directly is applied at once. Every officer of the ward is notified of each step.

## Configuration

`Payments:PayOs` in `appsettings.json` (no secrets there):

| Key | Meaning |
| --- | --- |
| `Enabled` | Off switch for `PAYOS` everywhere. |
| `ApiBaseUrl` | `https://api-merchant.payos.vn`, or `http://localhost:5199` for the fake server. |
| `PublicWebhookBaseUrl` | Public https origin payOS can reach (ngrok, the deployed API). Empty = no webhook, reconciliation only. |
| `FrontendBaseUrl` | Where payOS's hosted page sends the payer back. |
| `LinkLifetimeMinutes` | How long a link (and its QR) stays payable. Default 30. See "Payment window". |
| `CredentialKey` | Base64 of 32 random bytes that encrypts the keys. **User-secrets / environment only.** Development has a fallback; elsewhere `PAYOS` stays off without it. |

```powershell
dotnet user-secrets --project src/StreetBiz.API set Payments:PayOs:CredentialKey (
  [Convert]::ToBase64String((1..32 | ForEach-Object { Get-Random -Maximum 256 }) -as [byte[]]))
```

## Payment window: how long a payer has

A payment page or QR is payable for a limited time, and an unpaid order does not freeze the
customer's cart forever.

| Provider | Window | How it is enforced |
| --- | --- | --- |
| payOS | `Payments:PayOs:LinkLifetimeMinutes` (30) | Sent as `expiredAt` when the link is opened; stored with the link (`ExpiresAt`). The pay screen counts down to it (`bankTransfer.expiresAt`) and takes the QR away at 0. payOS then reports the link `EXPIRED`, which the status check turns into FAILED. |
| MoMo | `Payments:Momo:OrderLifetimeMinutes` (30; MoMo accepts 10–1440, anything else is clamped; 0 = MoMo's own default) | Sent as `orderExpireTime` (minutes) in the create request; it is not part of the signed text. MoMo then reports the order expired (result code 1005 = FAILED). |

**Verify once on MoMo's test environment.** `orderExpireTime` is taken from MoMo's collection-link
documentation and could not be confirmed against the `captureWallet` request page from here (the
page refuses automated reads). Open one checkout and check the payUrl really expires; if MoMo rejects
the field, set `OrderLifetimeMinutes` to 0.

**StreetBiz's own deadline.** The payment sweep (`PaymentSweepIntervalMinutes`, default 5) asks the
provider about every online order payment older than `StalePaymentPolicy.CheckAfter` (30 min) —
payOS orders with the household's keys, MoMo orders with the platform's — and applies a final answer
like a callback. If the provider still reports nothing final once the window plus
`StalePaymentPolicy.OrderExpiryGrace` (15 min) has passed, the order is **cancelled** and the customer
told, which unfreezes the cart. It is skipped when the provider has no known window (`0`, ZaloPay,
URL-template gateways), cannot be reached, or refused the keys: whether it was paid is then unknown,
so nothing is closed on a guess. A transfer that still lands after the order was closed is recorded
and raised as **surplus** (a payment alert), never applied or lost.

A fee instalment is not cancelled with its link: its transaction is closed FAILED (by the status
check or the sweep), the instalment stays payable, and the vendor opens a new attempt. An attempt
that has ended is never replayed: `POST .../checkout` with the **same** `Idempotency-Key` as an ended
attempt answers `409` (`CheckoutAttemptEnded`), because a new link opened on a closed transaction
could not be stored, so its transfer would match nothing. The web app uses a new key for every new
attempt after a closed transfer or a `409`.

## Trying it without money: the fake payOS server

payOS has **no test environment**: a real link moves real money. `scripts/payos-fake/server.mjs`
(Node, no dependencies) speaks the same merchant API and sends correctly signed webhooks:

```powershell
node scripts/payos-fake/server.mjs                      # http://localhost:5199 ; control page: /dev
$env:Payments__PayOs__ApiBaseUrl = 'http://localhost:5199'
$env:Payments__PayOs__PublicWebhookBaseUrl = 'http://localhost:5023'   # the API itself
dotnet run --project src/StreetBiz.API
```

Connect the demo keys it lists on `/dev` (one ward, two households) in the app's **Tài khoản nhận
tiền**. Open a pay link (or `/dev`) and press **Khách đã trả**: a signed webhook reaches the API and
the fee/order settles. **Tắt webhook** simulates a lost webhook to see reconciliation settle it;
**Chuyển lần 2** sends a second transfer (surplus).

## Trying it with real payOS

1. Make a channel at https://my.payos.vn with a bank account you own; copy Client ID, API Key,
   Checksum Key.
2. Expose the API (`ngrok http 5023`) and set `PublicWebhookBaseUrl` to its https origin.
3. Connect the keys in the app, then pay a **small amount** to your own account.
4. Check the points marked "to verify" below against payOS's current documentation.

To verify against real payOS (the code is conservative about all of them: an unknown status is
treated as not settled, a `429` skips the round and retries on the next one): the full list of
payment-link statuses; the exact body of the webhook payOS sends while registering the URL; the
`description` length rule for a linked bank account; API rate limits; and the conditions of payOS's
free plan.

## Database

`PayeeAccounts` (one per household or ward; encrypted keys, `webhook_token`), `PenaltyPaymentReceipts`
(one waiting receipt per fine), and on `PaymentTransactions`: `payee_account_id` and
`checkout_payload`. `PAYOS` joins the provider CHECKs (and `TREASURY` on transactions). The schema
lives only in `db/StreetBiz_SQL_Server.sql`; there are no migrations, so an existing local database
must be rebuilt (`scripts/setup-local-db.ps1 -Recreate`, which destroys its data: back up first).

## Tests

`PayOsPaymentGatewayTests`, `CredentialProtectorTests`, `PayeeAccountRepositoryTests`,
`PayeePaymentRepositoryTests`, `PenaltyReceiptRepositoryTests` (Infrastructure),
`PayeePaymentHandlerTests`, `PayoutAccountAndReceiptTests` (Application), `PayOsEndpointTests`,
`UploadsControllerTests` (API).
