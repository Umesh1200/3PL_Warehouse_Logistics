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

async function switchHeaderFacility(page: Page, facilityCode: string) {
  const select = page.locator('header select').first();
  await expect(select).toBeVisible({ timeout: 15000 });
  const options = await select.locator('option').allTextContents();
  const matchIdx = options.findIndex((o) => o.includes(facilityCode));
  expect(matchIdx, `Facility ${facilityCode} not found in header switcher: ${options.join(', ')}`).toBeGreaterThanOrEqual(0);
  const value = await select.locator('option').nth(matchIdx).getAttribute('value');
  expect(value).toBeTruthy();
  await select.selectOption(value!);
}

test.describe('Phase 7.5.3 Live Backend Workforce Intelligence E2E (All 20 Mandatory Scenarios)', () => {
  test('Multi-country NP/NPR & US/USD workflows, RBAC privacy/cost gating, missing schedule/wage, obsolete-response fencing, error/retry, and 4-viewport responsiveness', async ({ page, request }) => {
    test.setTimeout(120000);

    const suffix = randomUUID().replace(/-/g, '').slice(0, 6).toUpperCase();
    const todayIso = new Date().toISOString().slice(0, 10);
    const { token: adminToken } = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const adminHeaders = { Authorization: `Bearer ${adminToken}` };

    // 1. Provision Nepal (NP / NPR / Asia/Kathmandu), US (existing FAC-ORD1), and Unscheduled/Unwaged facility
    const npFacResp = await request.post(`${API_BASE}/api/v1/facilities`, {
      headers: adminHeaders,
      data: {
        facilityCode: `KTM753${suffix}`,
        name: `Kathmandu Workforce Hub ${suffix}`,
        countryCode: 'NP',
        timezone: 'Asia/Kathmandu',
        defaultCurrencyCode: 'NPR',
        addressLine1: 'Ring Road, Lalitpur',
        city: 'Kathmandu',
        stateOrProvince: 'Bagmati',
        postalCode: '44600',
      },
    });
    expect(npFacResp.ok(), `Failed creating NP facility: ${await npFacResp.text()}`).toBe(true);
    const npFac = await npFacResp.json();
    const npFacId: string = npFac.id;

    const noSchedResp = await request.post(`${API_BASE}/api/v1/facilities`, {
      headers: adminHeaders,
      data: {
        facilityCode: `NOS753${suffix}`,
        name: `Unscheduled Site ${suffix}`,
        countryCode: 'US',
        timezone: 'UTC',
        defaultCurrencyCode: 'USD',
        addressLine1: '100 Test Way',
        city: 'Austin',
        stateOrProvince: 'TX',
        postalCode: '73301',
      },
    });
    expect(noSchedResp.ok(), `Failed creating NoSched facility: ${await noSchedResp.text()}`).toBe(true);
    const noSchedFac = await noSchedResp.json();
    const noSchedFacId: string = noSchedFac.id;

    // Fetch existing US facility (FAC-ORD1)
    const facListResp = await request.get(`${API_BASE}/api/v1/facilities`, { headers: adminHeaders });
    expect(facListResp.ok()).toBe(true);
    const facList: Array<{ id: string; facilityCode: string }> = await facListResp.json();
    const usFac = facList.find((f) => f.facilityCode === 'FAC-ORD1') ?? facList[0];
    expect(usFac).toBeTruthy();
    const usFacId = usFac.id;

    // Provision 3 RBAC test users via real API + assign scoped roles via PostgreSQL:
    // (a) Self-View-Only Staff at NP, (b) WorkforceView-Only Staff (NO CostView) at NP, (c) Driver user
    const createUser = async (email: string, first: string, last: string, userType: string, assignedFacilityId: string | null) => {
      const r = await request.post(`${API_BASE}/api/v1/users`, {
        headers: adminHeaders,
        data: { email, password: 'User123!@#', firstName: first, lastName: last, userType, assignedFacilityId },
      });
      expect(r.ok(), `Failed creating user ${email}: ${await r.text()}`).toBe(true);
      return await r.json();
    };

    const selfEmail = `self.wf.${suffix.toLowerCase()}@3pl.test`;
    const npWorker2Email = `worker2.wf.${suffix.toLowerCase()}@3pl.test`;
    const mgrNoCostEmail = `mgr.nocost.${suffix.toLowerCase()}@3pl.test`;
    const driverEmail = `drv.wf.${suffix.toLowerCase()}@3pl.test`;

    const selfUser = await createUser(selfEmail, 'Sita', 'Gurung', 'Staff', npFacId);
    const npWorker2User = await createUser(npWorker2Email, 'Hari', 'Thapa', 'Staff', npFacId);
    const mgrNoCostUser = await createUser(mgrNoCostEmail, 'Bikash', 'Shrestha', 'Staff', npFacId);
    const driverUser = await createUser(driverEmail, 'Ram', 'Driver', 'Driver', null);

    // Seed authoritative FacilityCalendar, CurrencyMaster, Roles/Permissions, LaborStandardProfile,
    // DailyWorkerProductivitySummaries, WorkerTaskExecutionLogs, and WorkerIdleIntervalRecords directly into PostgreSQL
    const npStdId = randomUUID();
    const usStdId = randomUUID();
    const selfRoleId = Math.floor(60000 + Math.random() * 9000);
    const mgrRoleId = selfRoleId + 1;
    const rpBase = selfRoleId * 10;

    execSql(`
      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, created_at)
      VALUES
        ('NPR', '524', 'Nepalese Rupee', 'Rs', 2, true, true, NOW() AT TIME ZONE 'utc'),
        ('USD', '840', 'US Dollar', '$', 2, true, true, NOW() AT TIME ZONE 'utc')
      ON CONFLICT (currency_code) DO NOTHING;

      INSERT INTO facility_calendars (
        facility_calendar_id, facility_id, effective_from_utc, weekly_rest_days_csv,
        workday_start_local_time, workday_end_local_time, default_cutoff_local_time, config_revision, is_active, created_at
      ) VALUES
        ('${randomUUID()}', '${npFacId}', '2025-01-01T00:00:00Z', 'Saturday', '09:00:00', '17:30:00', '16:00:00', 1, true, NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${usFacId}', '2025-01-01T00:00:00Z', 'Saturday,Sunday', '08:00:00', '16:00:00', '15:00:00', 1, true, NOW() AT TIME ZONE 'utc')
      ON CONFLICT DO NOTHING;

      INSERT INTO roles (role_id, role_name, description, is_system_role, created_at) VALUES
        (${selfRoleId}, 'WF_SelfOnly_${suffix}', 'Self-view only', false, NOW() AT TIME ZONE 'utc'),
        (${mgrRoleId}, 'WF_MgrNoCost_${suffix}', 'WorkforceView without CostView', false, NOW() AT TIME ZONE 'utc');

      INSERT INTO role_permissions (role_perm_id, role_id, permission_key, access_level, created_at) VALUES
        (${rpBase + 1}, ${selfRoleId}, 'analytics:workforce:self-view', 'Read', NOW() AT TIME ZONE 'utc'),
        (${rpBase + 2}, ${mgrRoleId}, 'analytics:workforce:view', 'Read', NOW() AT TIME ZONE 'utc'),
        (${rpBase + 3}, ${mgrRoleId}, 'facilities:view', 'Read', NOW() AT TIME ZONE 'utc');

      INSERT INTO user_roles (user_id, role_id, assigned_at) VALUES
        ('${selfUser.id}', ${selfRoleId}, NOW() AT TIME ZONE 'utc'),
        ('${mgrNoCostUser.id}', ${mgrRoleId}, NOW() AT TIME ZONE 'utc');

      INSERT INTO labor_standard_profiles (
        profile_id, facility_id, activity_type, department,
        base_setup_seconds, seconds_per_unit, seconds_per_line, seconds_per_carton, seconds_per_pallet, seconds_per_travel_meter,
        equipment_factor, complexity_multiplier, version, effective_from_utc, is_active,
        default_shift_minutes, default_scheduled_break_minutes, currency_code, standard_hourly_wage_rate, created_at
      ) VALUES
        ('${npStdId}', '${npFacId}', 'Picking', 'Outbound', 30, 5, 0, 0, 0, 0, 1, 1, 1, '2025-01-01T00:00:00Z', true, 480, 30, 'NPR', 500, NOW() AT TIME ZONE 'utc'),
        ('${usStdId}', '${usFacId}', 'Packing', 'Packing', 20, 4, 0, 0, 0, 0, 1, 1, 1, '2025-01-01T00:00:00Z', true, 480, 30, 'USD', 25, NOW() AT TIME ZONE 'utc');

      -- NP today summary for selfUser (600 units, 1h actual, 3030s std -> 84.17% eff, 13.33% util, NPR 200/hr)
      -- Plus NP today summary for mgrNoCostUser (600 units, 1h actual, 3030s std -> 84.17% eff, NPR 600/hr, 0 idle -> proves unequal worker-specific idle cost NPR 100 vs facility-avg NPR 200!)
      -- Plus historical US summary for selfUser on yesterday (for cross-facility history isolation test!)
      -- Plus US today summary for mgrNoCostUser (120 units, 1h actual, 1h std -> 100% eff, USD 25)
      -- Plus NoSched today summary for driverUser with LEGACY NULL has_authoritative_schedule (proves P753-F04 LegacyUnknownProvenance!)
      INSERT INTO daily_worker_productivity_summaries (
        summary_id, worker_user_id, facility_id, department, date_utc, time_grain,
        total_shift_minutes, productive_work_minutes, idle_minutes, scheduled_break_minutes,
        tasks_completed, units_completed, lines_completed, cartons_completed, pallets_completed,
        actual_labor_hours, standard_labor_hours, labor_efficiency_percent, labor_utilization_percent,
        units_per_hour, lines_per_hour, cartons_per_hour, tasks_per_hour, performance_tier,
        hourly_wage_rate, total_labor_cost, labor_cost_per_unit, labor_cost_per_task,
        currency_code, wage_provenance_status, shift_minutes_source, has_authoritative_schedule,
        facility_local_date, facility_timezone, is_working_day, calendar_status,
        observed_break_minutes, overtime_minutes, unobserved_minutes, last_calculated_at_utc, created_at
      ) VALUES
        ('${randomUUID()}', '${selfUser.id}', '${npFacId}', 'Outbound', '${todayIso}T00:00:00Z', 'Daily',
         480, 60, 30, 30, 2, 600, 20, 0, 0, 1.0000, 0.8417, 84.17, 13.33, 600, 20, 0, 2, 'Developing',
         200, 200, 0.3333, 100, 'NPR', 'AuthoritativeEventWage', 'LaborStandardProfile', true,
         '${todayIso}', 'Asia/Kathmandu', true, 'WorkingDay', 30, 0, 360, NOW() AT TIME ZONE 'utc', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${npWorker2User.id}', '${npFacId}', 'Outbound', '${todayIso}T00:00:00Z', 'Daily',
         480, 60, 0, 30, 1, 600, 20, 0, 0, 1.0000, 0.8417, 84.17, 13.33, 600, 20, 0, 1, 'Developing',
         600, 600, 1.0000, 600, 'NPR', 'AuthoritativeEventWage', 'LaborStandardProfile', true,
         '${todayIso}', 'Asia/Kathmandu', true, 'WorkingDay', 0, 0, 390, NOW() AT TIME ZONE 'utc', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${selfUser.id}', '${usFacId}', 'Packing', ('${todayIso}'::date - INTERVAL '1 day'), 'Daily',
         480, 60, 0, 30, 1, 100, 10, 10, 0, 1.0000, 1.0000, 100.00, 13.33, 100, 10, 10, 1, 'Standard',
         25, 25, 0.2500, 25, 'USD', 'AuthoritativeEventWage', 'LaborStandardProfile', true,
         to_char(('${todayIso}'::date - INTERVAL '1 day'), 'YYYY-MM-DD'), 'America/Chicago', true, 'WorkingDay', 0, 0, 390, NOW() AT TIME ZONE 'utc', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${mgrNoCostUser.id}', '${usFacId}', 'Packing', '${todayIso}T00:00:00Z', 'Daily',
         480, 60, 15, 30, 1, 120, 12, 24, 0, 1.0000, 1.0000, 100.00, 13.33, 120, 12, 24, 1, 'Standard',
         25, 25, 0.2083, 25, 'USD', 'AuthoritativeEventWage', 'LaborStandardProfile', true,
         '${todayIso}', 'America/Chicago', true, 'WorkingDay', 0, 0, 375, NOW() AT TIME ZONE 'utc', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${driverUser.id}', '${noSchedFacId}', 'Outbound', '${todayIso}T00:00:00Z', 'Daily',
         480, 60, 20, 30, 1, 50, 5, 0, 0, 1.0000, 1.0000, 100.00, 13.33, 50, 5, 0, 1, 'Standard',
         0, 0, 0, 0, NULL, 'UnavailableMissingWage', NULL, NULL,
         '${todayIso}', 'UTC', NULL, 'CalendarNotConfigured', 0, NULL, NULL, NOW() AT TIME ZONE 'utc', NOW() AT TIME ZONE 'utc');

      INSERT INTO worker_task_execution_logs (
        execution_log_id, task_id, activity_type, worker_user_id, facility_id, department,
        units_processed, lines_processed, cartons_processed, pallets_processed, travel_distance_meters,
        started_at_utc, completed_at_utc, actual_duration_seconds, standard_duration_seconds,
        standard_profile_id, standard_profile_version, variance_seconds, efficiency_percent,
        complexity, equipment, hourly_wage_rate, calculated_labor_cost,
        currency_code, wage_provenance_status, standard_evaluation_source, facility_local_date,
        event_shift_minutes, event_scheduled_break_minutes, event_has_authoritative_schedule,
        event_shift_minutes_source, event_facility_timezone, event_is_working_day, event_calendar_status,
        created_at
      ) VALUES
        ('${randomUUID()}', '${randomUUID()}', 'Picking', '${selfUser.id}', '${npFacId}', 'Outbound',
         600, 20, 0, 0, 45, '${todayIso}T04:00:00Z', '${todayIso}T05:00:00Z', 3600, 3030,
         '${npStdId}', 1, 570, 84.17, 'Standard', 'ManualCart', 200, 200,
         'NPR', 'AuthoritativeEventWage', 'ConfiguredLaborStandard', '${todayIso}',
         480, 30, true, 'LaborStandardProfile', 'Asia/Kathmandu', true, 'WorkingDay',
         NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${randomUUID()}', 'Picking', '${npWorker2User.id}', '${npFacId}', 'Outbound',
         600, 20, 0, 0, 45, '${todayIso}T04:00:00Z', '${todayIso}T05:00:00Z', 3600, 3030,
         '${npStdId}', 1, 570, 84.17, 'Standard', 'ManualCart', 600, 600,
         'NPR', 'AuthoritativeEventWage', 'ConfiguredLaborStandard', '${todayIso}',
         480, 30, true, 'LaborStandardProfile', 'Asia/Kathmandu', true, 'WorkingDay',
         NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${randomUUID()}', 'Packing', '${mgrNoCostUser.id}', '${usFacId}', 'Packing',
         120, 12, 24, 0, 10, '${todayIso}T08:00:00Z', '${todayIso}T09:00:00Z', 3600, 3600,
         '${usStdId}', 1, 0, 100.00, 'Standard', 'ManualCart', 25, 25,
         'USD', 'AuthoritativeEventWage', 'ConfiguredLaborStandard', '${todayIso}',
         480, 30, true, 'LaborStandardProfile', 'America/Chicago', true, 'WorkingDay',
         NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${randomUUID()}', 'Picking', '${driverUser.id}', '${noSchedFacId}', 'Outbound',
         50, 5, 0, 0, 10, '${todayIso}T06:00:00Z', '${todayIso}T07:00:00Z', 3600, 3600,
         NULL, 1, 0, 100.00, 'Standard', 'ManualCart', 0, 0,
         NULL, 'UnavailableMissingWage', 'FallbackUnconfiguredStandard', '${todayIso}',
         NULL, NULL, NULL, NULL, NULL, NULL, NULL,
         NOW() AT TIME ZONE 'utc');

      INSERT INTO worker_idle_interval_records (
        idle_record_id, worker_user_id, facility_id, department,
        started_at_utc, ended_at_utc, duration_minutes, duration_seconds,
        reason_code, supervisor_approved, notes, created_at
      ) VALUES
        ('${randomUUID()}', '${selfUser.id}', '${npFacId}', 'Outbound',
         '${todayIso}T05:00:00Z', '${todayIso}T05:30:00Z', 30, 1800, 'ScheduledBreak', true, 'Lunch break', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${selfUser.id}', '${npFacId}', 'Outbound',
         '${todayIso}T05:30:00Z', '${todayIso}T06:00:00Z', 30, 1800, 'WaitingForReplenishment', false, 'Pallet replenishment wait', NOW() AT TIME ZONE 'utc');
    `);

    // -------------------------------------------------------------------------
    // SCENARIOS 1–12 & 15: SuperAdmin full multi-country workflow (NP/NPR, US/USD, NoSched)
    // -------------------------------------------------------------------------
    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.locator('a[href="/app/analytics/workforce"]').first().click();
    await expect(page.getByTestId('workforce-intelligence-page')).toBeVisible({ timeout: 20000 });

    // Switch to Nepal (NP / NPR / Asia/Kathmandu)
    await switchHeaderFacility(page, `KTM753${suffix}`);
    await expect(page.getByTestId('workforce-overview-kpis')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('kpi-blended-efficiency')).toContainText('84.2%');
    await expect(page.getByTestId('kpi-overview-labor-cost')).toContainText('NPR 800.00');
    await expect(page.getByTestId('workforce-dept-table-panel')).toContainText('Outbound');

    // Scenario 4 & 5: Worker Productivity & Task Execution drill-down
    await page.getByTestId('workforce-tab-productivity').click();
    await expect(page.getByTestId('workforce-worker-roster-panel')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('workforce-worker-roster-panel')).toContainText('Sita Gurung');
    await expect(page.getByTestId('workforce-task-logs-panel')).toContainText('Profile v1');
    await expect(page.getByTestId('workforce-task-logs-panel')).toContainText('+570.0');

    // Scenario 6: Utilization & Idle Analysis
    await page.getByTestId('workforce-tab-utilization').click();
    await expect(page.getByTestId('worker-time-breakdown-chart')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('workforce-idle-intervals-panel')).toContainText('WaitingForReplenishment');
    await expect(page.getByTestId('workforce-idle-intervals-panel')).toContainText('ScheduledBreak');

    // Scenario 8 & 9 & 15 & P753-F03-R01 & P753-F07:
    // Authoritative Total = NPR 800.00 (direct 200 + 600, auth idle 0.00);
    // Estimated Idle (Separate) = NPR 100.00 (selfUser 30m @ NPR 200/hr, NOT facility avg NPR 200/hr; ScheduledBreak excluded!), Est. Total = NPR 900.00!
    await page.getByTestId('workforce-tab-costs-standards').click();
    await expect(page.getByTestId('workforce-cost-analysis-section')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('kpi-total-labor-cost')).toContainText('NPR 800.00');
    await expect(page.getByTestId('kpi-idle-labor-cost')).toContainText('NPR 0.00');
    await expect(page.getByTestId('kpi-idle-labor-cost')).toContainText('Estimated Idle (Separate): NPR 100.00');
    await expect(page.getByTestId('kpi-idle-labor-cost')).toContainText('Est. Total: NPR 900.00');
    await expect(page.getByTestId('cost-idle-method-pill')).toContainText('EstimatedWorkerNearestTask12h');
    await expect(page.getByTestId('cost-estimated-idle-pill')).toContainText('30.0 min');
    await expect(page.getByTestId('currency-partition-NPR')).toBeVisible();

    // P753-F06 & F07: Consumed standard cannot be materially mutated via PUT (HTTP 400/409/422)
    const mutateConsumed = await request.put(`${API_BASE}/api/v1/analytics/workforce/standards/${npStdId}`, {
      headers: { ...adminHeaders, 'X-Facility-Id': npFacId },
      data: { baseSetupSeconds: 99 },
    });
    expect([400, 409, 422]).toContain(mutateConsumed.status());

    // Create a new Engineered Labor Standard via UI form
    await page.locator('#std-dept').fill(`ColdChain_${suffix}`);
    await page.locator('#std-base').fill('40');
    await page.locator('#std-unit').fill('6');
    await page.locator('#std-currency').fill('NPR');
    await page.locator('#std-wage').fill('520');
    await page.getByTestId('save-labor-standard-btn').click();
    await expect(page.getByTestId('labor-standard-form-message')).toContainText('Created engineered labor standard profile', { timeout: 15000 });
    await expect(page.getByTestId('workforce-standards-panel')).toContainText(`ColdChain_${suffix}`);

    // P753-F02 & F07: Authorized Historical Reconstruction recalculation from Overview tab
    await page.getByTestId('workforce-tab-overview').click();
    await expect(page.getByTestId('workforce-recalculate-btn')).toBeVisible({ timeout: 15000 });
    await page.getByTestId('workforce-recalculate-btn').click();
    await expect(page.getByTestId('workforce-recalc-banner')).toContainText('HistoricalReconstruction', { timeout: 15000 });
    await page.getByTestId('workforce-tab-costs-standards').click();
    await expect(page.getByTestId('workforce-cost-analysis-section')).toBeVisible({ timeout: 15000 });

    // Scenario 10: Switch to US/USD facility & verify exact USD cost
    await switchHeaderFacility(page, usFac.facilityCode);
    await expect(page.getByTestId('kpi-total-labor-cost')).toContainText('USD 25.00', { timeout: 15000 });

    // Scenario 12 & P753-F04: Switch to Legacy-NULL Unscheduled/Unwaged facility & verify LegacyUnknownProvenance + unavailable monetary evidence
    await switchHeaderFacility(page, `NOS753${suffix}`);
    await expect(page.getByTestId('cost-unavailable-notice')).toContainText('UnavailableMissingWage', { timeout: 15000 });
    await page.getByTestId('workforce-tab-overview').click();
    await expect(page.getByTestId('workforce-no-schedule-notice')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('kpi-blended-utilization')).toContainText('Unavailable (No Schedule)');

    // Scenario 19: Synchronized delayed obsolete-response protection on facility switch
    await switchHeaderFacility(page, `KTM753${suffix}`);
    await expect(page.getByTestId('kpi-overview-labor-cost')).toContainText('NPR 800.00', { timeout: 15000 });
    let releaseDelayed!: () => void;
    const delayedGate = new Promise<void>((resolve) => { releaseDelayed = resolve; });
    await page.route(`**/api/v1/analytics/workforce/facility/${npFacId}?*`, async (route) => {
      await delayedGate;
      try {
        await route.continue();
      } catch {
        // Request was legitimately aborted by AbortController during facility switch
      }
    });
    await page.getByTestId('workforce-refresh-btn').click();
    await switchHeaderFacility(page, usFac.facilityCode);
    await expect(page.getByTestId('kpi-overview-labor-cost')).toContainText('USD 25.00', { timeout: 15000 });
    releaseDelayed();
    await page.unroute(`**/api/v1/analytics/workforce/facility/${npFacId}?*`);
    await expect(page.getByTestId('kpi-overview-labor-cost')).toContainText('USD 25.00');

    // Scenario 20a: Transient 500 error -> Retry recovery
    let failOnce = true;
    await page.route(`**/api/v1/analytics/workforce/facility/${usFacId}?*`, async (route) => {
      if (failOnce) {
        failOnce = false;
        await route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ error: 'Transient 500' }) });
        return;
      }
      try {
        await route.continue();
      } catch {
        // ignore
      }
    });
    await page.getByTestId('workforce-refresh-btn').click();
    await expect(page.getByTestId('workforce-overview-error')).toBeVisible({ timeout: 15000 });
    await page.unroute(`**/api/v1/analytics/workforce/facility/${usFacId}?*`);
    await page.getByTestId('workforce-overview-error').getByRole('button', { name: /Retry/i }).click();
    await expect(page.getByTestId('workforce-overview-kpis')).toBeVisible({ timeout: 15000 });

    // Scenario 20b: 4-viewport responsive verification across ALL 4 tabs
    await switchHeaderFacility(page, `KTM753${suffix}`);
    await expect(page.getByTestId('workforce-overview-kpis')).toBeVisible({ timeout: 15000 });
    const viewports = [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ];
    for (const vp of viewports) {
      await page.setViewportSize(vp);
      for (const tabKey of ['overview', 'productivity', 'utilization', 'costs-standards']) {
        await page.getByTestId(`workforce-tab-${tabKey}`).click();
        await expect(page.getByTestId('workforce-intelligence-page')).toBeVisible();
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expect(overflow, `Overflow > 4px at ${vp.width}x${vp.height} tab=${tabKey}`).toBeLessThanOrEqual(4);
      }
    }
    await page.setViewportSize({ width: 1440, height: 900 });

    // -------------------------------------------------------------------------
    // SCENARIO 13, 14, 16, 17, 18: RBAC Privacy, Cost Confidentiality, Cross-Facility Isolation & Principal Denials
    // -------------------------------------------------------------------------
    // 14 & 16 & 17: WorkforceView WITHOUT WorkforceCostView (mgrNoCostUser at NP)
    const { token: mgrToken } = await apiLogin(request, mgrNoCostEmail, 'User123!@#');
    const directCostDeny = await request.get(
      `${API_BASE}/api/v1/analytics/workforce/facility/${npFacId}/cost-analysis`,
      { headers: { Authorization: `Bearer ${mgrToken}`, 'X-Facility-Id': npFacId } }
    );
    expect(directCostDeny.status()).toBe(403);

    // Cross-facility worker history isolation: selfUser has NP (today) and US (yesterday) rows; NP manager gets ONLY NP row!
    const histApi = await request.get(
      `${API_BASE}/api/v1/analytics/workforce/worker/${selfUser.id}?startDateUtc=2025-01-01T00:00:00Z&endDateUtc=2027-01-01T00:00:00Z`,
      { headers: { Authorization: `Bearer ${mgrToken}`, 'X-Facility-Id': npFacId } }
    );
    expect(histApi.ok()).toBe(true);
    const histBody: Array<{ facilityId: string; hourlyWageRate: number | null }> = await histApi.json();
    expect(histBody.length).toBe(1);
    expect(histBody[0].facilityId).toBe(npFacId);
    expect(histBody[0].hourlyWageRate ?? null).toBeNull();

    // P753-F05 & F07: Direct HTTP rejection of unauthorized monetary config mutation (WorkforceManageStandards without WorkforceCostView)
    const unauthWageMutation = await request.post(`${API_BASE}/api/v1/analytics/workforce/standards`, {
      headers: { Authorization: `Bearer ${mgrToken}`, 'X-Facility-Id': npFacId },
      data: {
        activityType: 'Receiving',
        department: 'Inbound',
        baseSetupSeconds: 20,
        facilityId: npFacId,
        currencyCode: 'NPR',
        standardHourlyWageRate: 450,
      },
    });
    expect(unauthWageMutation.status()).toBe(403);

    // P753-F05 & F07: Live DB cost permission revocation mid-session (grant -> verify 200 -> revoke in DB -> verify immediate 403 with SAME JWT!)
    execSql(`
      INSERT INTO role_permissions (role_perm_id, role_id, permission_key, access_level, created_at)
      VALUES (${rpBase + 9}, ${mgrRoleId}, 'analytics:workforce:cost-view', 'Read', NOW() AT TIME ZONE 'utc');
    `);
    const { token: mgrCostToken } = await apiLogin(request, mgrNoCostEmail, 'User123!@#');
    const costBeforeRevoke = await request.get(
      `${API_BASE}/api/v1/analytics/workforce/facility/${npFacId}/cost-analysis`,
      { headers: { Authorization: `Bearer ${mgrCostToken}`, 'X-Facility-Id': npFacId } }
    );
    expect(costBeforeRevoke.status()).toBe(200);

    execSql(`DELETE FROM role_permissions WHERE role_perm_id = ${rpBase + 9};`);
    const costAfterRevoke = await request.get(
      `${API_BASE}/api/v1/analytics/workforce/facility/${npFacId}/cost-analysis`,
      { headers: { Authorization: `Bearer ${mgrCostToken}`, 'X-Facility-Id': npFacId } }
    );
    expect(costAfterRevoke.status()).toBe(403);

    await loginUi(page, mgrNoCostEmail, 'User123!@#');
    await page.goto('/app/analytics/workforce');
    await expect(page.getByTestId('workforce-overview-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('kpi-overview-labor-cost')).toHaveCount(0);
    await page.getByTestId('workforce-tab-costs-standards').click();
    await expect(page.getByTestId('workforce-cost-restricted-notice')).toBeVisible({ timeout: 15000 });

    // 13: Self-view-only Staff experience
    await loginUi(page, selfEmail, 'User123!@#');
    await page.goto('/app/analytics/workforce');
    await expect(page.getByTestId('workforce-self-view-banner')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('workforce-tab-overview')).toHaveCount(0);
    await expect(page.getByTestId('workforce-worker-selector')).toHaveCount(0);

    // 18: Driver & Client denials (UI + HTTP 403)
    const { token: clientToken } = await apiLogin(request, CLIENT_EMAIL, CLIENT_PASSWORD);
    const clientApiDeny = await request.get(`${API_BASE}/api/v1/analytics/workforce/facility/${npFacId}`, {
      headers: { Authorization: `Bearer ${clientToken}` },
    });
    expect(clientApiDeny.status()).toBe(403);

    await loginUi(page, CLIENT_EMAIL, CLIENT_PASSWORD);
    await page.goto('/app/analytics/workforce');
    await expect(page.getByTestId('workforce-client-denied')).toBeVisible({ timeout: 15000 });

    const { token: drvToken } = await apiLogin(request, driverEmail, 'User123!@#');
    const drvApiDeny = await request.get(`${API_BASE}/api/v1/analytics/workforce/facility/${npFacId}`, {
      headers: { Authorization: `Bearer ${drvToken}` },
    });
    expect(drvApiDeny.status()).toBe(403);
  });
});
