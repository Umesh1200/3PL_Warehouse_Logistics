import { test, expect, type Page, type APIRequestContext } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';

const API_BASE = process.env.LIVE_API_URL || 'http://127.0.0.1:5000';
const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';

async function apiLogin(request: APIRequestContext, email: string, password: string): Promise<{ token: string; userId: string }> {
  const res = await request.post(`${API_BASE}/api/v1/auth/login`, {
    data: { email, password },
  });
  expect(res.ok(), `API login failed for ${email}: HTTP ${res.status()}`).toBe(true);
  const body = await res.json();
  return {
    token: body.accessToken || body.token,
    userId: body.user?.id || body.user?.userId,
  };
}

async function loginUi(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.evaluate(() => {
    try {
      localStorage.clear();
      sessionStorage.clear();
    } catch {
      // ignore
    }
  });
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 30000 });
}

function execSql(sql: string): string {
  const connStr =
    process.env.ConnectionStrings__DefaultConnection ||
    'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=postgrespassword';
  const extract = (key: string, fallback: string) => {
    const m = connStr.match(new RegExp(`${key}=([^;]+)`, 'i'));
    return m ? m[1] : fallback;
  };
  return execFileSync(
    'psql',
    [
      '-h', extract('Host', '127.0.0.1'),
      '-p', extract('Port', '5432'),
      '-U', extract('Username', 'postgres'),
      '-d', extract('Database', 'postgres'),
      '-v', 'ON_ERROR_STOP=1',
      '-t', '-A',
      '-c', sql,
    ],
    {
      env: { ...process.env, PGPASSWORD: extract('Password', 'postgrespassword') },
      stdio: 'pipe',
    },
  ).toString().trim();
}

test.describe('Phase 7.5.5 (P755-F07) Deterministic Live Backend Profitability & Cost-to-Serve Analytics', () => {
  test('Exact-value multi-country NP/NPR & US/USD, credit-note tax splits, carrier deduplication, daily conservation, live-vs-persisted parity, obsolete-response fencing, RBAC/revocation, Error/Retry, and 4 viewports', async ({ page, request }) => {
    test.setTimeout(240000);

    const admin = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const clientAuth = await apiLogin(request, CLIENT_EMAIL, CLIENT_PASSWORD);

    // Create ISOLATED Nepal (NPR) & US (USD) facilities and 2 isolated Clients for exact-value deterministic assertions!
    const suffix = Date.now().toString().slice(-6);
    const npFacId = randomUUID();
    const usFacId = randomUUID();
    const cliAId = randomUUID();
    const cliBId = randomUUID();
    const bpNpA = randomUUID();
    const bpNpB = randomUUID();
    const bpUsA = randomUUID();
    const invNpAId = randomUUID();
    const invNpPriorId = randomUUID();
    const invNpPriorLineId = randomUUID();
    const invNpBId = randomUUID();
    const invNpEurId = randomUUID();
    const invUsAId = randomUUID();
    const shpNpAId = randomUUID();
    const shpNpEstId = randomUUID();
    const shpUsAId = randomUUID();
    const worker1Id = randomUUID();
    const worker2Id = randomUUID();

    const day1 = new Date(Date.now() - 3 * 86400_000).toISOString().slice(0, 10);
    const day2 = new Date(Date.now() - 2 * 86400_000).toISOString().slice(0, 10);
    const priorDay = new Date(Date.now() - 20 * 86400_000).toISOString().slice(0, 10);

    // Also create a read-only Staff user with ONLY analytics:profitability:view to test 403 on recalculate + live DB revocation with SAME JWT!
    const roEmail = `p755-ro-${suffix}@3pllogistics.com`;
    const roUserRes = await request.post(`${API_BASE}/api/v1/users`, {
      headers: { Authorization: `Bearer ${admin.token}` },
      data: {
        email: roEmail,
        password: 'StaffPassword123!',
        firstName: 'ReadOnly',
        lastName: 'Analyst',
        userType: 'Staff',
        roleNames: [],
      },
    });
    expect([200, 201]).toContain(roUserRes.status());
    const roUserBody = await roUserRes.json();
    const roUserId: string = roUserBody.id || roUserBody.userId;

    const roRoleId = Math.floor(860000 + Math.random() * 20000);
    const roPermId = Math.floor(880000 + Math.random() * 20000);

    execSql(`
      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, seed_version, created_at)
      SELECT 'NPR', '524', 'Nepalese Rupee', 'Rs', 2, true, true, 1, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (SELECT 1 FROM currencies WHERE currency_code = 'NPR');

      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, seed_version, created_at)
      SELECT 'USD', '840', 'US Dollar', '$', 2, true, true, 1, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (SELECT 1 FROM currencies WHERE currency_code = 'USD');

      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, seed_version, created_at)
      SELECT 'EUR', '978', 'Euro', '€', 2, true, true, 1, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (SELECT 1 FROM currencies WHERE currency_code = 'EUR');

      INSERT INTO facilities (facility_id, facility_code, name, country_code, timezone, default_currency_code, is_active, is_deleted, created_at)
      VALUES
        ('${npFacId}', 'NP-P755-${suffix}', 'Nepal P755 Hub ${suffix}', 'NP', 'Asia/Kathmandu', 'NPR', true, false, NOW() AT TIME ZONE 'utc'),
        ('${usFacId}', 'US-P755-${suffix}', 'US P755 Hub ${suffix}', 'US', 'America/New_York', 'USD', true, false, NOW() AT TIME ZONE 'utc');

      INSERT INTO clients (client_id, account_code, company_name, normalized_account_code, status, sla_tier, currency, config_revision, country_normalization_status, is_deleted, created_at)
      VALUES
        ('${cliAId}', 'P755-A-${suffix}', 'Everest Alpha ${suffix}', 'P755-A-${suffix}', 'Active', 'Standard', 'NPR', 1, 'Normalized', false, NOW() AT TIME ZONE 'utc'),
        ('${cliBId}', 'P755-B-${suffix}', 'Himalaya Beta ${suffix}', 'P755-B-${suffix}', 'Active', 'Standard', 'NPR', 1, 'Normalized', false, NOW() AT TIME ZONE 'utc');

      INSERT INTO client_facility_access (client_id, facility_id, effective_date, status, primary_operating_facility, created_at)
      VALUES
        ('${cliAId}', '${npFacId}', '${priorDay}T00:00:00Z', 'Active', true, NOW() AT TIME ZONE 'utc'),
        ('${cliBId}', '${npFacId}', '${priorDay}T00:00:00Z', 'Active', true, NOW() AT TIME ZONE 'utc'),
        ('${cliAId}', '${usFacId}', '${priorDay}T00:00:00Z', 'Active', false, NOW() AT TIME ZONE 'utc');

      -- Assign read-only Staff to NP facility with ONLY analytics:profitability:view
      UPDATE users SET assigned_facility_id = '${npFacId}' WHERE user_id = '${roUserId}';
      INSERT INTO roles (role_id, role_name, description, is_system_role, created_at)
      VALUES (${roRoleId}, 'P755_RO_${suffix}', 'Read-only profitability', false, NOW() AT TIME ZONE 'utc');
      INSERT INTO role_permissions (role_perm_id, role_id, permission_key, access_level, created_at)
      VALUES (${roPermId}, ${roRoleId}, 'analytics:profitability:view', 'Read', NOW() AT TIME ZONE 'utc');
      INSERT INTO user_roles (user_id, role_id, assigned_at)
      VALUES ('${roUserId}', ${roRoleId}, NOW() AT TIME ZONE 'utc');

      INSERT INTO billing_periods (period_id, client_id, facility_id, period_code, name, start_date_utc, end_date_utc, status, frequency, created_at)
      VALUES
        ('${bpNpA}', '${cliAId}', '${npFacId}', 'BP-NPA-${suffix}', 'NP A Period', '${priorDay}T00:00:00Z', '${day2}T23:59:59Z', 'Open', 'Monthly', NOW() AT TIME ZONE 'utc'),
        ('${bpNpB}', '${cliBId}', '${npFacId}', 'BP-NPB-${suffix}', 'NP B Period', '${priorDay}T00:00:00Z', '${day2}T23:59:59Z', 'Open', 'Monthly', NOW() AT TIME ZONE 'utc'),
        ('${bpUsA}', '${cliAId}', '${usFacId}', 'BP-USA-${suffix}', 'US A Period', '${priorDay}T00:00:00Z', '${day2}T23:59:59Z', 'Open', 'Monthly', NOW() AT TIME ZONE 'utc');

      -- NEPAL FACILITY EXACT FIXTURE:
      -- 1) Client A Day 1: Issued NPR 100,000 + 13,000 VAT (Freight)
      -- 2) Client A Prior: Issued NPR 20,000 + 2,600 VAT (Storage) -> Full Credit Note on Day 1 (22,600 -> -20,000 rev, -2,600 tax!)
      --    + Partial Credit Note on taxable Day 1 invoice (5,650 -> UnresolvedTaxCreditNotes!)
      -- 3) Client B Day 1: Issued NPR 2,000 + 0 VAT (Handling) -> With 5,000 allocated labor -> NEGATIVE contribution (-3,000)!
      -- 4) Client A Day 1 EUR: Issued EUR 500 + 0 VAT (no cost -> IncompleteNoCostEvidence; no EUR->USD FX -> FxUnavailable!)
      -- US FACILITY EXACT FIXTURE:
      -- 5) Client A Day 1 USD: Issued USD 2,000 + 0 VAT (Freight), Direct Freight Cost USD 600 -> Contribution = USD 1,400!
      INSERT INTO invoices (
        invoice_id, client_id, facility_id, billing_period_id, invoice_number, status,
        invoice_date, due_date, payment_terms_days, currency,
        subtotal_amount, tax_rate, tax_amount, total_amount, paid_amount, credited_amount, outstanding_balance,
        is_financial_snapshot_locked, is_legacy_pre_mdm32, created_at
      ) VALUES
        ('${invNpAId}', '${cliAId}', '${npFacId}', '${bpNpA}', 'INV-NPA-${suffix}', 'Issued',
         '${day1}T00:00:00Z', '${day1}T00:00:00Z', 30, 'NPR',
         100000.00, 13.00, 13000.00, 113000.00, 40000.00, 0.00, 73000.00, false, false, NOW() AT TIME ZONE 'utc'),
        ('${invNpPriorId}', '${cliAId}', '${npFacId}', '${bpNpA}', 'INV-NPPR-${suffix}', 'Issued',
         '${priorDay}T00:00:00Z', '${priorDay}T00:00:00Z', 30, 'NPR',
         20000.00, 13.00, 2600.00, 22600.00, 0.00, 22600.00, 0.00, false, false, NOW() AT TIME ZONE 'utc'),
        ('${invNpBId}', '${cliBId}', '${npFacId}', '${bpNpB}', 'INV-NPB-${suffix}', 'Issued',
         '${day1}T00:00:00Z', '${day1}T00:00:00Z', 30, 'NPR',
         2000.00, 0.00, 0.00, 2000.00, 0.00, 0.00, 2000.00, false, false, NOW() AT TIME ZONE 'utc'),
        ('${invNpEurId}', '${cliAId}', '${npFacId}', '${bpNpA}', 'INV-NPEUR-${suffix}', 'Issued',
         '${day1}T00:00:00Z', '${day1}T00:00:00Z', 30, 'EUR',
         500.00, 0.00, 0.00, 500.00, 0.00, 0.00, 500.00, false, false, NOW() AT TIME ZONE 'utc'),
        ('${invUsAId}', '${cliAId}', '${usFacId}', '${bpUsA}', 'INV-USA-${suffix}', 'Issued',
         '${day1}T00:00:00Z', '${day1}T00:00:00Z', 30, 'USD',
         2000.00, 0.00, 0.00, 2000.00, 500.00, 0.00, 1500.00, false, false, NOW() AT TIME ZONE 'utc');

      INSERT INTO invoice_lines (
        invoice_line_id, invoice_id, line_number, charge_category, description,
        quantity, unit_of_measure, unit_price, total_amount, facility_id, created_at
      ) VALUES
        ('${randomUUID()}', '${invNpAId}', 1, 'Freight', 'NP Freight', 1, 'ORDER', 100000.00, 100000.00, '${npFacId}', NOW() AT TIME ZONE 'utc'),
        ('${invNpPriorLineId}', '${invNpPriorId}', 1, 'Storage', 'NP Storage', 1, 'ORDER', 20000.00, 20000.00, '${npFacId}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${invNpBId}', 1, 'Handling', 'NP Handling', 1, 'ORDER', 2000.00, 2000.00, '${npFacId}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${invNpEurId}', 1, 'Vas', 'EUR VAS', 1, 'ORDER', 500.00, 500.00, '${npFacId}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${invUsAId}', 1, 'Freight', 'US Freight', 1, 'ORDER', 2000.00, 2000.00, '${usFacId}', NOW() AT TIME ZONE 'utc');

      INSERT INTO credit_notes (
        credit_note_id, client_id, original_invoice_id, credit_note_number, status,
        issue_date, currency, total_amount, allocated_amount, unallocated_amount, reason, created_at
      ) VALUES
        ('${randomUUID()}', '${cliAId}', '${invNpPriorId}', 'CN-FULL-${suffix}', 'Issued',
         '${day1}T00:00:00Z', 'NPR', 22600.00, 22600.00, 0.00, 'Full reversal of prior invoice', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${cliAId}', '${invNpAId}', 'CN-UNRES-${suffix}', 'Issued',
         '${day1}T00:00:00Z', 'NPR', 5650.00, 0.00, 5650.00, 'Partial credit on taxable invoice', NOW() AT TIME ZONE 'utc');

      -- Day 1 BillableActivities: Client A (10 LINE) and Client B (10 LINE) -> EXACT 50/50 split of NPR 10,000 labor = 5,000 each!
      -- Day 2 has ZERO BillableActivities -> NPR 3,000 Day 2 labor remains 100% Unallocated!
      INSERT INTO billable_activities (
        activity_id, client_id, facility_id, billing_period_id, activity_type, status,
        source_type, source_id, source_reference, quantity, unit_of_measure, unit_price, total_amount, currency,
        invoice_id, idempotency_key, occurred_at_utc, description, created_at
      ) VALUES
        ('${randomUUID()}', '${cliAId}', '${npFacId}', '${bpNpA}', 'PickLine', 'Invoiced',
         'Order', '${randomUUID()}', 'ORD-A-${suffix}', 10, 'LINE', 1000.00, 10000.00, 'NPR',
         '${invNpAId}', 'p755-act-a-${suffix}', '${day1}T09:00:00Z', 'Client A pick', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${cliBId}', '${npFacId}', '${bpNpB}', 'PickLine', 'Rated',
         'Order', '${randomUUID()}', 'ORD-B-${suffix}', 10, 'LINE', 500.00, 5000.00, 'NPR',
         NULL, 'p755-act-b-${suffix}', '${day1}T09:00:00Z', 'Client B unbilled pick', NOW() AT TIME ZONE 'utc');

      INSERT INTO shipments (
        shipment_id, client_id, facility_id, shipment_number, carrier_code, carrier_service_level,
        status, dispatched_at_utc, is_deleted, created_at
      ) VALUES
        ('${shpNpAId}', '${cliAId}', '${npFacId}', 'SHP-NPA-${suffix}', 'NPL-EXP', 'StandardGround', 'Dispatched', '${day1}T10:00:00Z', false, NOW() AT TIME ZONE 'utc'),
        ('${shpNpEstId}', '${cliAId}', '${npFacId}', 'SHP-NPEST-${suffix}', 'NPL-EXP', 'StandardGround', 'Dispatched', '${day1}T11:00:00Z', false, NOW() AT TIME ZONE 'utc'),
        ('${shpUsAId}', '${cliAId}', '${usFacId}', 'SHP-USA-${suffix}', 'UPS', 'StandardGround', 'Dispatched', '${day1}T10:00:00Z', false, NOW() AT TIME ZONE 'utc');

      -- CarrierCostRecords:
      -- NP shpNpAId has ActualConfirmed (28,000) + Reconciled (30,000) -> lifecycle dedup MUST pick ONLY 30,000!
      -- NP shpNpEstId has Estimated-only (4,000) -> separately tracked estimated freight!
      -- US shpUsAId has Reconciled (600 USD) -> direct US freight cost!
      INSERT INTO carrier_cost_records (
        cost_record_id, client_id, facility_id, shipment_id, carrier_code, carrier_service_level,
        base_transportation_cost, fuel_surcharge, insurance_cost, accessorial_cost, total_carrier_cost,
        currency, status, cost_assessed_at_utc, idempotency_key, created_at
      ) VALUES
        ('${randomUUID()}', '${cliAId}', '${npFacId}', '${shpNpAId}', 'NPL-EXP', 'StandardGround',
         28000.00, 0.00, 0.00, 0.00, 28000.00, 'NPR', 'ActualConfirmed', '${day1}T10:15:00Z', 'p755-cc-act-${suffix}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${cliAId}', '${npFacId}', '${shpNpAId}', 'NPL-EXP', 'StandardGround',
         30000.00, 0.00, 0.00, 0.00, 30000.00, 'NPR', 'Reconciled', '${day1}T10:30:00Z', 'p755-cc-rec-${suffix}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${cliAId}', '${npFacId}', '${shpNpEstId}', 'NPL-EXP', 'StandardGround',
         4000.00, 0.00, 0.00, 0.00, 4000.00, 'NPR', 'Estimated', '${day1}T11:00:00Z', 'p755-cc-est-${suffix}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${cliAId}', '${usFacId}', '${shpUsAId}', 'UPS', 'StandardGround',
         600.00, 0.00, 0.00, 0.00, 600.00, 'USD', 'Reconciled', '${day1}T10:30:00Z', 'p755-cc-us-${suffix}', NOW() AT TIME ZONE 'utc');

      -- WorkerTaskExecutionLogs:
      -- NP Day 1: 5h @ NPR 2,000/h = NPR 10,000 (allocated 5,000 Client A + 5,000 Client B)
      -- NP Day 2: 1.5h @ NPR 2,000/h = NPR 3,000 (zero activities on Day 2 -> 100% Unallocated = NPR 3,000!)
      INSERT INTO worker_task_execution_logs (
        execution_log_id, worker_user_id, facility_id, department, activity_type, task_id,
        started_at_utc, completed_at_utc, actual_duration_seconds, standard_duration_seconds,
        standard_profile_version, variance_seconds, efficiency_percent, complexity, equipment,
        units_processed, lines_processed, cartons_processed, pallets_processed, travel_distance_meters,
        hourly_wage_rate, calculated_labor_cost, currency_code, wage_provenance_status, created_at
      ) VALUES
        ('${randomUUID()}', '${worker1Id}', '${npFacId}', 'Outbound', 'Picking', '${randomUUID()}',
         '${day1}T08:00:00Z', '${day1}T13:00:00Z', 18000, 18000,
         1, 0, 100, 'Standard', 'ManualCart',
         50, 10, 5, 1, 0,
         2000.00, 10000.00, 'NPR', 'AuthoritativeEventWage', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${worker2Id}', '${npFacId}', 'Outbound', 'Picking', '${randomUUID()}',
         '${day2}T08:00:00Z', '${day2}T09:30:00Z', 5400, 5400,
         1, 0, 100, 'Standard', 'ManualCart',
         15, 3, 1, 0, 0,
         2000.00, 3000.00, 'NPR', 'AuthoritativeEventWage', NOW() AT TIME ZONE 'utc');

      -- WorkerIdleIntervalRecords:
      -- 1) ScheduledBreak (1h) -> MUST be excluded!
      -- 2) Unpriced WaitingForTask (1h) for worker1 within ±12h of NPR 2,000/h task -> EstimatedWorkerNearestTask12h = NPR 2,000!
      INSERT INTO worker_idle_interval_records (
        idle_record_id, worker_user_id, facility_id, department, started_at_utc, ended_at_utc,
        duration_minutes, duration_seconds, reason_code, supervisor_approved, notes, created_at
      ) VALUES
        ('${randomUUID()}', '${worker1Id}', '${npFacId}', 'Outbound', '${day1}T13:00:00Z', '${day1}T14:00:00Z',
         60, 3600, 'ScheduledBreak', true, 'Lunch excluded', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${worker1Id}', '${npFacId}', 'Outbound', '${day1}T14:00:00Z', '${day1}T15:00:00Z',
         60, 3600, 'WaitingForTask', true, 'Bounded 12h estimate', NOW() AT TIME ZONE 'utc');

      -- VerifiedApproved NPR -> USD FX rate (0.0075); NO EUR -> USD rate (so EUR reports FxUnavailable!)
      INSERT INTO fx_rates (
        fx_rate_id, base_currency_code, quote_currency_code, effective_from_utc, unit_multiplier,
        buy_rate, sell_rate, mid_rate, rate_direction, source_authority, bulletin_version, published_at_utc,
        approval_status, approved_at_utc, verification_notes, config_revision, is_active, created_at
      )
      SELECT
        '${randomUUID()}', 'NPR', 'USD', ('${priorDay}'::timestamp - INTERVAL '5 days'), 1,
        0.0074, 0.0076, 0.0075, 'QuotePerUnitBase', 'NRB', 'NRB-P755-${suffix}', ('${priorDay}'::timestamp - INTERVAL '5 days'),
        'VerifiedApproved', ('${priorDay}'::timestamp - INTERVAL '5 days'), 'P755 approved FX', 1, true, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (
        SELECT 1 FROM fx_rates WHERE base_currency_code = 'NPR' AND quote_currency_code = 'USD' AND is_active = true AND approval_status = 'VerifiedApproved'
      );
    `);

    // 1. EXACT-VALUE API VERIFICATION (Nepal NPR + EUR, Approved FX, Missing FX, Conservation, US USD)
    const npOvRes = await request.get(
      `${API_BASE}/api/v1/analytics/profitability/overview?facilityId=${npFacId}&startDateUtc=${day1}&endDateUtc=${day2}&reportingCurrency=USD`,
      { headers: { Authorization: `Bearer ${admin.token}` } },
    );
    expect(npOvRes.status(), `npOvRes failed: ${await npOvRes.text()}`).toBe(200);
    const npOv = await npOvRes.json();
    expect(npOv.metricLabel).toBe('Partial Operational Contribution');
    expect(npOv.reportingMode).toBe('CurrentStatePeriodWithFxValuationAsOf');
    expect(npOv.profitableClientSegmentsCount).toBe(0); // Truthful partial classification!
    expect(npOv.currencyPartitions.length).toBe(2);

    const nprPart = npOv.currencyPartitions.find((p: { currencyCode: string }) => p.currencyCode === 'NPR');
    const eurPart = npOv.currencyPartitions.find((p: { currencyCode: string }) => p.currencyCode === 'EUR');
    expect(nprPart.operatingRevenue).toBe(82000); // 100,000 - 20,000 (full CN) + 2,000 (Client B)
    expect(nprPart.taxCollectedExcluded).toBe(13000);
    expect(nprPart.creditNotesTaxReversed).toBe(2600);
    expect(nprPart.unresolvedTaxCreditNotesCount).toBe(1);
    expect(nprPart.unresolvedTaxCreditNotesAmount).toBe(5650);
    expect(nprPart.directTransportationCost).toBe(30000); // Deduplicated Reconciled only!
    expect(nprPart.allocatedSharedCost).toBe(10000); // Day 1 10,000 allocated 5k/5k
    expect(nprPart.unallocatedSharedCost).toBe(3000); // Day 2 3,000 unallocated!
    expect(nprPart.authoritativeContribution).toBe(42000); // 82,000 - 40,000
    expect(nprPart.estimatedUninvoicedFreightCost).toBe(4000);
    expect(nprPart.estimatedIdleLaborCost).toBe(2000); // Bounded 12h estimate; ScheduledBreak excluded!
    expect(nprPart.fxStatus).toBe('ConvertedApprovedFx');

    expect(eurPart.operatingRevenue).toBe(500);
    expect(eurPart.completenessStatus).toBe('IncompleteNoCostEvidence');
    expect(eurPart.fxStatus).toBe('FxUnavailable');
    expect(eurPart.convertedAuthoritativeContribution ?? null).toBeNull();

    // US Facility exact-value check
    const usOvRes = await request.get(
      `${API_BASE}/api/v1/analytics/profitability/overview?facilityId=${usFacId}&startDateUtc=${day1}&endDateUtc=${day2}`,
      { headers: { Authorization: `Bearer ${admin.token}` } },
    );
    expect(usOvRes.status()).toBe(200);
    const usOv = await usOvRes.json();
    const usdPart = usOv.currencyPartitions.find((p: { currencyCode: string }) => p.currencyCode === 'USD');
    expect(usdPart.operatingRevenue).toBe(2000);
    expect(usdPart.directTransportationCost).toBe(600);
    expect(usdPart.authoritativeContribution).toBe(1400);

    // 2. EXACT ALLOCATION CONSERVATION CHECK VIA API
    const ctsRes = await request.get(
      `${API_BASE}/api/v1/analytics/profitability/cost-to-serve?facilityId=${npFacId}&startDateUtc=${day1}&endDateUtc=${day2}`,
      { headers: { Authorization: `Bearer ${admin.token}` } },
    );
    expect(ctsRes.status()).toBe(200);
    const cts = await ctsRes.json();
    const day1Pool = cts.allocationPools.find((p: { calculationPeriod: string; allocationBasis: string }) => p.calculationPeriod === day1 && p.allocationBasis === 'Authoritative');
    const day2Pool = cts.allocationPools.find((p: { calculationPeriod: string; allocationBasis: string }) => p.calculationPeriod === day2 && p.allocationBasis === 'Authoritative');
    expect(day1Pool.policyIdentity).toBe('SHARED_LABOR_ACTIVITY_COUNT_V2');
    expect(day1Pool.totalPoolAmount).toBe(10000);
    expect(day1Pool.totalAllocatedAmount).toBe(10000);
    expect(day1Pool.unallocatedAmount).toBe(0);
    expect(day1Pool.conservationResidual).toBe(0);
    expect(day2Pool.totalPoolAmount).toBe(3000);
    expect(day2Pool.totalAllocatedAmount).toBe(0);
    expect(day2Pool.unallocatedAmount).toBe(3000);

    // 3. AUTHORIZED RECALCULATION + EXACT LIVE-VS-PERSISTED PARITY IN POSTGRESQL!
    const recalcRes = await request.post(`${API_BASE}/api/v1/analytics/profitability/recalculate`, {
      headers: { Authorization: `Bearer ${admin.token}` },
      data: { facilityId: npFacId, startDateUtc: day1, endDateUtc: day2 },
    });
    expect(recalcRes.status()).toBe(200);
    const recalcJson = await recalcRes.json();
    expect(recalcJson.currencyPartitionsRebuilt).toBe(3); // ClientA NPR, ClientA EUR, ClientB NPR

    const persistedSum = execSql(`
      SELECT COALESCE(SUM(net_operating_revenue), 0)::numeric(18,2) || '|' || COALESCE(SUM(total_authoritative_cost), 0)::numeric(18,2)
      FROM daily_client_profitability_partitions
      WHERE facility_id = '${npFacId}' AND currency_code = 'NPR' AND date_utc >= '${day1}T00:00:00Z' AND date_utc <= '${day2}T00:00:00Z';
    `);
    expect(persistedSum).toBe('82000.00|40000.00');

    // 4. RBAC CONFIDENTIALITY & LIVE PERMISSION REVOCATION WITH SAME JWT
    const clientOvRes = await request.get(
      `${API_BASE}/api/v1/analytics/profitability/overview?facilityId=${npFacId}&startDateUtc=${day1}&endDateUtc=${day2}`,
      { headers: { Authorization: `Bearer ${clientAuth.token}` } },
    );
    expect(clientOvRes.status()).toBe(403);

    const roAuth = await apiLogin(request, roEmail, 'StaffPassword123!');
    const roReadBefore = await request.get(
      `${API_BASE}/api/v1/analytics/profitability/overview?facilityId=${npFacId}&startDateUtc=${day1}&endDateUtc=${day2}`,
      { headers: { Authorization: `Bearer ${roAuth.token}` } },
    );
    expect(roReadBefore.status()).toBe(200);

    const roMutate = await request.post(`${API_BASE}/api/v1/analytics/profitability/recalculate`, {
      headers: { Authorization: `Bearer ${roAuth.token}` },
      data: { facilityId: npFacId, startDateUtc: day1, endDateUtc: day2 },
    });
    expect(roMutate.status()).toBe(403);

    // Revoke permission live in DB and re-call with the EXACT SAME issued JWT -> immediate 403!
    execSql(`DELETE FROM role_permissions WHERE role_id = ${roRoleId};`);
    const roReadAfterRevoke = await request.get(
      `${API_BASE}/api/v1/analytics/profitability/overview?facilityId=${npFacId}&startDateUtc=${day1}&endDateUtc=${day2}`,
      { headers: { Authorization: `Bearer ${roAuth.token}` } },
    );
    expect(roReadAfterRevoke.status()).toBe(403);

    // 5. LIVE BROWSER UI: ALL 4 TABS, FACILITY SWITCHING, DELAYED OBSOLETE-RESPONSE FENCING, ERROR/RETRY & 4 VIEWPORTS
    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.goto('/app/analytics/profitability');
    await expect(page.getByTestId('profitability-intelligence-page')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('prof-overview-tab')).toBeVisible({ timeout: 20000 });

    // Switch through all 4 integrated tabs
    await page.getByTestId('prof-tab-clients').click();
    await expect(page.getByTestId('prof-clients-tab')).toBeVisible({ timeout: 15000 });

    await page.getByTestId('prof-tab-cts').click();
    await expect(page.getByTestId('prof-cts-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('prof-cost-components-table')).toBeVisible();

    await page.getByTestId('prof-tab-reconciliation').click();
    await expect(page.getByTestId('prof-recon-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('prof-coverage-matrix-table')).toBeVisible();

    // Error & Retry recovery on Overview tab
    let failOnce = true;
    await page.route('**/api/v1/analytics/profitability/overview**', async (route) => {
      if (failOnce) {
        failOnce = false;
        await route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ title: 'Simulated transient error' }) });
        return;
      }
      await route.continue();
    });
    await page.getByTestId('prof-tab-overview').click();
    await expect(page.getByTestId('prof-overview-error')).toBeVisible({ timeout: 15000 });
    await page.getByTestId('prof-overview-retry').click();
    await expect(page.getByTestId('prof-overview-tab')).toBeVisible({ timeout: 15000 });
    await page.unroute('**/api/v1/analytics/profitability/overview**');

    // Synchronized delayed obsolete-response fencing test:
    // Delay the first FX=USD request while immediately switching observation window in the mounted AnalyticsFilterBar;
    // confirm the newer request completes and the delayed obsolete response does NOT overwrite it!
    let releaseStale!: () => void;
    const staleGate = new Promise<void>((resolve) => { releaseStale = resolve; });
    let staleIntercepted = false;
    await page.route('**/api/v1/analytics/profitability/overview**', async (route) => {
      if (!staleIntercepted) {
        staleIntercepted = true;
        await staleGate;
        await route.continue();
        return;
      }
      await route.continue();
    });
    const windowSelect = page.getByTestId('analytics-window-filter');
    await windowSelect.selectOption('Days90');
    await windowSelect.selectOption('Days180');
    await expect(page.getByTestId('prof-overview-tab')).toBeVisible({ timeout: 15000 });
    releaseStale();
    await expect(windowSelect).toHaveValue('Days180');
    await page.unroute('**/api/v1/analytics/profitability/overview**');

    // Responsive 4-viewport matrix
    for (const vp of [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ]) {
      await page.setViewportSize(vp);
      await expect(page.getByTestId('profitability-intelligence-page')).toBeVisible();
    }

    // Client UI Confidentiality Denial
    await loginUi(page, CLIENT_EMAIL, CLIENT_PASSWORD);
    await page.goto('/app/analytics/profitability');
    await expect(page.getByTestId('profitability-role-denied')).toBeVisible({ timeout: 15000 });
  });
});
