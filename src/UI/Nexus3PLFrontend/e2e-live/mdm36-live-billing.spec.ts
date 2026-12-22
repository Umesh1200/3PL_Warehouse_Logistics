import { test, expect, Page } from '@playwright/test';
import { expandNavGroup } from './helpers/shellNav';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const LIVE_SCREENSHOT_DIR = path.resolve(__dirname, '../../../docs/audits/mdm36-live');

const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';

async function assertNoHorizontalOverflow(page: Page, label: string) {
  const overflow = await page.evaluate(() => {
    const doc = document.documentElement;
    return doc.scrollWidth > window.innerWidth;
  });
  expect(overflow, `Horizontal overflow detected on ${label}`).toBe(false);
}

async function loginLiveUser(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 15000 });
}

test.describe('MDM-3.6 Live Backend Billing & Tax Frontend E2E', () => {
  test.beforeAll(() => {
    fs.mkdirSync(LIVE_SCREENSHOT_DIR, { recursive: true });
  });

  test('executes full commercial workflow (RateCard -> Activity Rating -> Preview -> Committed Run -> Invoice Approve/Issue -> Payment/Statement -> CreditNote -> Mobile/RBAC)', async ({ page, request, browser }) => {
    const suffix = Date.now().toString().slice(-6);

    // 1. Login as SuperAdmin
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const { accessToken } = await loginResp.json();
    await expect.poll(() => page.evaluate(() => localStorage.getItem('nexus_active_facility_id')), { timeout: 15000 }).toBeTruthy();
    const activeFacilityId = await page.evaluate(() => localStorage.getItem('nexus_active_facility_id'));
    expect(activeFacilityId).toBeTruthy();
    const headers: Record<string, string> = {
      Authorization: `Bearer ${accessToken}`,
      'X-Facility-Id': activeFacilityId!,
    };

    // Ensure an active LegalEntity, TaxJurisdiction & TaxRateRule exist for the active facility's country
    const facResp = await request.get(`/api/v1/facilities/${activeFacilityId}`, { headers });
    expect(facResp.ok()).toBe(true);
    const activeFac = await facResp.json();
    const facCountry = activeFac.countryCode || 'US';

    const leListResp = await request.get(`/api/v1/legal-entities?countryCode=${facCountry}&isActive=true`, { headers });
    const leList = leListResp.ok() ? await leListResp.json() : [];
    const matchedLe = activeFac.defaultLegalEntityId
      ? leList.find((le: { id: string }) => le.id === activeFac.defaultLegalEntityId) || leList[0]
      : leList[0];
    let legalEntityId: string = matchedLe?.id ?? activeFac.defaultLegalEntityId;
    let facCurrency: string = matchedLe?.defaultCurrencyCode || (facCountry === 'NP' ? 'NPR' : 'USD');
    if (!legalEntityId) {
      const createLe = await request.post('/api/v1/legal-entities', {
        headers,
        data: {
          legalCode: `LE${suffix}`,
          legalName: `Live E2E Legal ${suffix}`,
          countryCode: facCountry,
          taxIdentifierType: facCountry === 'NP' ? 1 : 3,
          taxRegistrationNumber: facCountry === 'NP' ? '601234567' : '12-3456789',
          registeredAddressLine1: '100 Logistics Way',
          registeredCity: facCountry === 'NP' ? 'Kathmandu' : 'Chicago',
          registeredPostalCode: facCountry === 'NP' ? '44600' : '60601',
          isCbmsMandated: facCountry === 'NP',
          iroSoftwarePermitRef: facCountry === 'NP' ? 'IRD-E2E-2083' : null,
          defaultCurrencyCode: facCurrency,
        },
      });
      expect(createLe.ok()).toBe(true);
      const createdLe = await createLe.json();
      legalEntityId = createdLe.id;
      facCurrency = createdLe.defaultCurrencyCode || facCurrency;
    }

    // Create an isolated client for this commercial E2E run (prevents collisions with seeded schedules/invoices)
    const cliCode = `BIL${suffix}`;
    const createCliResp = await request.post('/api/v1/clients', {
      headers,
      data: {
        accountCode: cliCode,
        companyName: `Billing E2E Client ${suffix}`,
        currency: facCurrency,
      },
    });
    expect(createCliResp.ok()).toBe(true);
    const client = await createCliResp.json();
    expect(client?.id).toBeTruthy();

    const jurListResp = await request.get(`/api/v1/tax-jurisdictions?countryCode=${facCountry}&isActive=true`, { headers });
    const jurList = jurListResp.ok() ? await jurListResp.json() : [];
    let taxJurisdictionId: string = jurList[0]?.id;
    if (!taxJurisdictionId) {
      const createJur = await request.post('/api/v1/tax-jurisdictions', {
        headers,
        data: {
          jurisdictionCode: `JUR-${suffix}`,
          name: `Live E2E Jurisdiction ${suffix}`,
          countryCode: facCountry,
          jurisdictionLevel: 1,
          taxAuthorityName: facCountry === 'NP' ? 'IRD' : 'State Revenue',
          defaultCurrencyCode: facCurrency,
        },
      });
      expect(createJur.ok()).toBe(true);
      taxJurisdictionId = (await createJur.json()).id;
    }

    const rulesResp = await request.get(`/api/v1/tax-rate-rules?taxJurisdictionId=${taxJurisdictionId}&isActive=true`, { headers });
    const rulesList = rulesResp.ok() ? await rulesResp.json() : [];
    if (!rulesList.length) {
      const createRule = await request.post('/api/v1/tax-rate-rules', {
        headers,
        data: {
          taxJurisdictionId,
          legalEntityId,
          ruleCode: `RULE-${suffix}`,
          ruleName: `Live E2E Tax Rule ${suffix}`,
          taxType: facCountry === 'NP' ? 1 : 3,
          exemptionTreatment: 1,
          calculationBasis: 1,
          ratePercentage: 0,
          effectiveFromUtc: '2026-01-01T00:00:00Z',
        },
      });
      expect(createRule.ok()).toBe(true);
    }

    // Navigate to /app/billing
    await expandNavGroup(page, 'Billing & finance');
    const billingLink = page.locator('aside a[href="/app/billing"]').first();
    await billingLink.waitFor({ state: 'visible', timeout: 15000 });
    await billingLink.click();
    await page.waitForURL('**/app/billing', { timeout: 15000 });

    await page.locator('#billing-client-search').fill(cliCode);
    const clientSelect = page.getByTestId('billing-client-select');
    await expect(clientSelect.locator(`option[value="${client.id}"]`)).toBeAttached({ timeout: 15000 });
    await clientSelect.selectOption(client.id);

    // 2. Configure Rate Card + Effective Schedule + Pricing Line via UI
    await page.getByRole('tab', { name: /Rate Cards & Schedules/i }).click();
    await page.getByRole('button', { name: 'New Rate Card' }).click();
    const rcCode = `RC-E2E-${suffix}`;
    await page.locator('#new-rc-code').fill(rcCode);
    await page.locator('#new-rc-name').fill(`Live E2E Rate Card ${suffix}`);
    await page.locator('#new-rc-curr').fill(facCurrency);
    const createRcRespPromise = page.waitForResponse((r) => r.url().includes('/api/v1/rate-cards') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create', exact: true }).click();
    const createRcResp = await createRcRespPromise;
    const createRcText = await createRcResp.text();
    expect(createRcResp.ok(), `Create RateCard HTTP ${createRcResp.status()}: ${createRcText}`).toBe(true);
    await expect(page.getByText(rcCode).first()).toBeVisible({ timeout: 15000 });

    // Activate Rate Card, Add Schedule, Add Line (InboundReceiving = 1, PALLET, 250), Activate Schedule
    await page.getByRole('button', { name: 'Activate', exact: true }).click();
    await expect(page.getByText('Rate card activated.')).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Add Schedule' }).click();
    await expect(page.locator('#sched-from')).toBeVisible({ timeout: 10000 });
    await page.getByRole('button', { name: 'Add Schedule' }).last().click();
    await expect(page.getByText('Schedule added.')).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Add Line' }).first().click();
    await expect(page.locator('#line-uom')).toBeVisible({ timeout: 10000 });
    await page.locator('#line-act').selectOption('1');
    await page.locator('#line-uom').fill('PALLET');
    await page.locator('#line-rate').fill('250');
    await page.getByRole('button', { name: 'Add Line' }).last().click();
    await expect(page.getByText('Pricing line added.')).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Activate Schedule' }).first().click();
    await expect(page.getByText(/Schedule v\d+ activated/)).toBeVisible({ timeout: 15000 });
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-desktop-ratecards.png'), fullPage: true });

    // Verify persisted client, rate card & schedule currencies + Active status + effective-rate resolution
    expect(String(client.currency).toUpperCase()).toBe(facCurrency.toUpperCase());
    const rcListResp = await request.get(`/api/v1/rate-cards?clientId=${client.id}`, { headers });
    expect(rcListResp.ok()).toBe(true);
    const rcList = await rcListResp.json();
    const persistedRc = rcList.find((r: { rateCardCode: string }) => r.rateCardCode === rcCode);
    expect(persistedRc?.id).toBeTruthy();
    expect(String(persistedRc.status)).toMatch(/Active|2/);
    expect(String(persistedRc.currency).toUpperCase()).toBe(facCurrency.toUpperCase());

    const rcDetailResp = await request.get(`/api/v1/rate-cards/${persistedRc.id}`, { headers });
    expect(rcDetailResp.ok()).toBe(true);
    const rcDetail = await rcDetailResp.json();
    const activeSched = rcDetail.schedules?.find((s: { status: string | number }) => /Active|2/.test(String(s.status)));
    expect(activeSched?.id).toBeTruthy();
    expect(String(activeSched.currency).toUpperCase()).toBe(facCurrency.toUpperCase());

    const activityOccurredAtUtc = new Date().toISOString();
    expect(new Date(activeSched.effectiveFromUtc).getTime()).toBeLessThanOrEqual(new Date(activityOccurredAtUtc).getTime());
    if (activeSched.effectiveToUtc) {
      expect(new Date(activeSched.effectiveToUtc).getTime()).toBeGreaterThanOrEqual(new Date(activityOccurredAtUtc).getTime());
    }

    const effRateResp = await request.get(
      `/api/v1/rate-cards/effective-rate?activityType=1&clientId=${client.id}&facilityId=${activeFacilityId}&occurredAtUtc=${encodeURIComponent(activityOccurredAtUtc)}&currency=${encodeURIComponent(facCurrency)}`,
      { headers },
    );
    expect(effRateResp.ok()).toBe(true);
    const effRate = await effRateResp.json();
    expect(String(effRate.schedule?.currency).toUpperCase()).toBe(facCurrency.toUpperCase());
    expect(String(effRate.line?.activityType)).toMatch(/InboundReceiving|1/);
    expect(String(effRate.line?.unitOfMeasure).toUpperCase()).toBe('PALLET');
    expect(Number(effRate.line?.baseRate)).toBe(250);

    // 3. Create Billing Period via UI, seed BillableActivity via real API, then Rate Batch via UI
    await page.getByRole('tab', { name: /Billing Periods & Runs/i }).click();
    await page.getByRole('button', { name: 'New Billing Period' }).click();
    const bpCode = `BP-E2E-${suffix}`;
    await page.locator('#bp-code').fill(bpCode);
    await page.locator('#bp-name').fill(`Live Period ${suffix}`);
    await page.getByRole('button', { name: 'Create Period' }).click();
    await expect(page.getByText(bpCode).first()).toBeVisible({ timeout: 15000 });

    const periodsResp = await request.get(`/api/v1/billing/periods?clientId=${client.id}`, { headers });
    expect(periodsResp.ok()).toBe(true);
    const periodsList = await periodsResp.json();
    const createdPeriod = periodsList.find((p: { periodCode: string }) => p.periodCode === bpCode);
    expect(createdPeriod?.id).toBeTruthy();

    const actResp = await request.post('/api/v1/billing/activities', {
      headers,
      data: {
        clientId: client.id,
        facilityId: activeFacilityId,
        activityType: 1,
        sourceType: 'LiveE2E',
        sourceId: crypto.randomUUID(),
        sourceReference: `ACT-E2E-${suffix}`,
        quantity: 2,
        unitOfMeasure: 'PALLET',
        occurredAtUtc: activityOccurredAtUtc,
        idempotencyKey: `K-E2E-${suffix}`,
        description: 'Live E2E Inbound Receiving',
        billingPeriodId: createdPeriod.id,
      },
    });
    expect(actResp.ok()).toBe(true);
    const createdActRes = await actResp.json();
    const persistedActsResp = await request.get(`/api/v1/billing/activities?clientId=${client.id}&periodId=${createdPeriod.id}`, { headers });
    expect(persistedActsResp.ok()).toBe(true);
    const persistedActs = await persistedActsResp.json();
    const persistedAct = persistedActs.find((a: { id: string }) => a.id === createdActRes.billableActivityId);
    expect(persistedAct?.id).toBeTruthy();
    expect(String(persistedAct.currency).toUpperCase()).toBe(facCurrency.toUpperCase());

    await page.getByRole('button', { name: 'Refresh' }).first().click();
    const rateBatchRespPromise = page.waitForResponse((r) => r.url().includes('/api/v1/billing/activities/rate-batch') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Rate Batch' }).click();
    const rateBatchResp = await rateBatchRespPromise;
    const rateBatchText = await rateBatchResp.text();
    expect(rateBatchResp.status(), `RateBatch HTTP ${rateBatchResp.status()}: ${rateBatchText}`).toBe(200);
    const rateBatchJson = JSON.parse(rateBatchText);
    expect(rateBatchJson.successfullyRatedCount, `RateBatch JSON: ${rateBatchText}`).toBe(1);
    expect(rateBatchJson.missingRateCount, `RateBatch JSON: ${rateBatchText}`).toBe(0);
    expect(Number(rateBatchJson.totalRatedAmount), `RateBatch JSON: ${rateBatchText}`).toBe(500);
    await expect(page.getByText(/Batch rating finished: 1 rated/i)).toBeVisible({ timeout: 15000 });

    // 4. Select LegalEntity & TaxJurisdiction, Preview Billing Run (non-mutating) -> Committed Billing Run
    await page.locator('#run-le').selectOption(legalEntityId);
    await page.locator('#run-jur').selectOption(taxJurisdictionId);
    await page.getByRole('button', { name: /Preview Billing Run/i }).click();
    await expect(page.getByText(/DRY-RUN PREVIEW/i)).toBeVisible({ timeout: 15000 });

    // Verify period is still Open after Preview
    const afterPreviewPeriod = await (await request.get(`/api/v1/billing/periods/${createdPeriod.id}`, { headers })).json();
    expect(String(afterPreviewPeriod.status)).toMatch(/Open|1/);

    await page.getByRole('button', { name: 'Execute Committed Billing Run' }).click();
    await expect(page.getByText('Confirm Committed Billing Run')).toBeVisible({ timeout: 10000 });
    const commitRunRespPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/billing/runs') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Execute Committed Run' }).click();
    const commitRunResp = await commitRunRespPromise;
    const commitRunText = await commitRunResp.text();
    expect(commitRunResp.status(), `CommittedRun HTTP ${commitRunResp.status()}: ${commitRunText}`).toBe(200);
    await expect(page.getByText(/COMMITTED BILLING RUN COMPLETED/i)).toBeVisible({ timeout: 15000 });

    // 5. Inspect, Approve & Issue the resulting Invoice via UI
    await page.getByRole('tab', { name: /Invoices, Credit Notes & Disputes/i }).click();
    const detailBtn = page.getByRole('button', { name: 'Detail' }).first();
    await expect(detailBtn).toBeVisible({ timeout: 15000 });
    await detailBtn.click();
    await expect(page.getByRole('button', { name: 'Approve' })).toBeVisible({ timeout: 15000 });
    await page.getByRole('button', { name: 'Approve' }).click();
    await expect(page.getByText(/approved and financial snapshot locked/i)).toBeVisible({ timeout: 15000 });
    await page.getByRole('button', { name: 'Issue' }).click();
    await expect(page.getByText(/issued\./i)).toBeVisible({ timeout: 15000 });
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-desktop-invoices.png'), fullPage: true });
    await assertNoHorizontalOverflow(page, 'billing-desktop-invoices');

    // 6. Create & Issue Credit Note on the issued invoice via UI
    await page.getByRole('button', { name: 'Create Credit Note' }).click();
    await expect(page.locator('#cn-reason')).toBeVisible({ timeout: 10000 });
    await page.locator('#cn-reason').fill(`Live E2E Credit ${suffix}`);
    await page.locator('#cn-desc').fill('Partial adjustment');
    await page.locator('#cn-price').fill('50');
    await page.getByRole('button', { name: 'Create Draft' }).click();
    await expect(page.getByText(/created in Draft/i)).toBeVisible({ timeout: 15000 });

    const issueCnBtn = page.getByRole('button', { name: 'Issue', exact: true }).last();
    await expect(issueCnBtn).toBeVisible({ timeout: 15000 });
    await issueCnBtn.click();
    await expect(page.getByText(/Credit note .* issued\./i)).toBeVisible({ timeout: 15000 });

    // Verify issued invoice & issued credit note before payment allocation
    const preAllocInvResp = await request.get(`/api/v1/invoices?clientId=${client.id}`, { headers });
    expect(preAllocInvResp.ok()).toBe(true);
    const preAllocInvs = await preAllocInvResp.json();
    expect(Array.isArray(preAllocInvs) && preAllocInvs.length).toBeGreaterThanOrEqual(1);
    const issuedInvoice = preAllocInvs[0];
    expect(String(issuedInvoice.status)).toMatch(/^(Issued|3)$/);
    expect(String(issuedInvoice.currency).toUpperCase()).toBe(facCurrency.toUpperCase());
    expect(Number(issuedInvoice.totalAmount)).toBe(500);
    expect(Number(issuedInvoice.outstandingBalance)).toBe(500);

    const persistedCnResp = await request.get(`/api/v1/invoices/credit-notes?clientId=${client.id}`, { headers });
    expect(persistedCnResp.ok()).toBe(true);
    const persistedCns = await persistedCnResp.json();
    expect(Array.isArray(persistedCns) && persistedCns.length).toBeGreaterThanOrEqual(1);
    expect(String(persistedCns[0].status)).toMatch(/^(Issued|2)$/);
    expect(String(persistedCns[0].currency).toUpperCase()).toBe(facCurrency.toUpperCase());
    expect(Number(persistedCns[0].totalAmount)).toBe(50);
    expect(Number(persistedCns[0].unallocatedAmount)).toBe(50);

    // 7. Record & Allocate Payment, then verify Customer Statement via UI
    await page.getByRole('tab', { name: /Payments & AR/i }).click();
    await page.getByRole('button', { name: 'Record Payment' }).click();
    await expect(page.locator('#pay-ref')).toBeVisible({ timeout: 10000 });
    await page.locator('#pay-ref').fill(`PAY-E2E-${suffix}`);
    await page.locator('#pay-amt').fill('200');
    await page.locator('#pay-curr').fill(facCurrency);
    await page.getByRole('button', { name: 'Record Payment' }).last().click();
    await expect(page.getByText(`Payment PAY-E2E-${suffix} recorded.`)).toBeVisible({ timeout: 15000 });

    // Verify persisted payment currency & unallocated amount match invoice currency before allocation
    const preAllocPayResp = await request.get(`/api/v1/payments?clientId=${client.id}`, { headers });
    expect(preAllocPayResp.ok()).toBe(true);
    const preAllocPays = await preAllocPayResp.json();
    expect(Array.isArray(preAllocPays) && preAllocPays.length).toBeGreaterThanOrEqual(1);
    const recordedPay = preAllocPays[0];
    expect(String(recordedPay.currency).toUpperCase()).toBe(String(issuedInvoice.currency).toUpperCase());
    expect(Number(recordedPay.unallocatedAmount)).toBe(200);

    await page.getByRole('button', { name: 'Allocate' }).first().click();
    await expect(page.locator('#alloc-inv')).toBeVisible({ timeout: 15000 });
    await page.locator('#alloc-inv').selectOption(issuedInvoice.id);
    const allocRespPromise = page.waitForResponse((r) => r.url().includes(`/api/v1/payments/${recordedPay.id}/allocate`) && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Allocate' }).last().click();
    const allocResp = await allocRespPromise;
    const allocText = await allocResp.text();
    expect(allocResp.status(), `Allocate HTTP ${allocResp.status()}: ${allocText}`).toBe(200);
    await expect(page.getByText('Payment allocated.')).toBeVisible({ timeout: 15000 });

    await page.locator('#stmt-curr').fill(facCurrency);
    const stmtRespPromise = page.waitForResponse((r) => r.url().includes('/api/v1/payments/statement') && r.request().method() === 'GET');
    await page.getByRole('button', { name: 'Load Statement' }).click();
    const stmtResp = await stmtRespPromise;
    const stmtText = await stmtResp.text();
    expect(stmtResp.status(), `Statement HTTP ${stmtResp.status()}: ${stmtText}`).toBe(200);
    const stmtJson = JSON.parse(stmtText);
    expect(String(stmtJson.currency).toUpperCase()).toBe(facCurrency.toUpperCase());
    expect(Number(stmtJson.totalInvoiced)).toBe(500);
    expect(Number(stmtJson.totalPaid)).toBe(200);
    expect(Number(stmtJson.totalOutstandingBalance)).toBe(300);
    await expect(page.getByText('Total Invoiced')).toBeVisible({ timeout: 15000 });
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-desktop-payments.png'), fullPage: true });

    // Verify persisted backend financial outcomes after UI actions
    const persistedInvResp = await request.get(`/api/v1/invoices?clientId=${client.id}`, { headers });
    expect(persistedInvResp.ok()).toBe(true);
    const persistedInvs = await persistedInvResp.json();
    expect(Array.isArray(persistedInvs) && persistedInvs.length).toBeGreaterThanOrEqual(1);
    expect(String(persistedInvs[0].status)).toMatch(/^(PartiallyPaid|5)$/);
    expect(String(persistedInvs[0].currency).toUpperCase()).toBe(facCurrency.toUpperCase());
    expect(Number(persistedInvs[0].totalAmount)).toBe(500);
    expect(Number(persistedInvs[0].paidAmount)).toBe(200);
    expect(Number(persistedInvs[0].outstandingBalance)).toBe(300);

    const persistedPayResp = await request.get(`/api/v1/payments?clientId=${client.id}`, { headers });
    expect(persistedPayResp.ok()).toBe(true);
    const persistedPays = await persistedPayResp.json();
    expect(Array.isArray(persistedPays) && persistedPays.length).toBeGreaterThanOrEqual(1);
    expect(String(persistedPays[0].currency).toUpperCase()).toBe(facCurrency.toUpperCase());
    expect(Number(persistedPays[0].allocatedAmount)).toBe(200);
    expect(Number(persistedPays[0].unallocatedAmount)).toBe(0);

    // 8. CBMS Readiness & Queue + Mobile Dialog & Tablet/Mobile Layout + Tax Masters Admin
    await page.getByRole('tab', { name: /CBMS Readiness & Queue/i }).click();
    await expect(page.getByText(/MDM-3\.5 \/ MDM-3\.6 Pre-Connector Boundary/i)).toBeVisible();
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-desktop-cbms.png'), fullPage: true });

    await page.setViewportSize({ width: 768, height: 1024 });
    await assertNoHorizontalOverflow(page, 'billing-tablet-768');
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-tablet.png'), fullPage: true });

    await page.setViewportSize({ width: 375, height: 812 });
    await assertNoHorizontalOverflow(page, 'billing-mobile-375');
    // Verify representative modal dialog at mobile viewport size (client still selected)
    await page.getByRole('tab', { name: /Payments & AR/i }).click();
    await page.getByRole('button', { name: 'Record Payment' }).click();
    await expect(page.locator('#pay-ref')).toBeVisible();
    await assertNoHorizontalOverflow(page, 'billing-mobile-modal-375');
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-mobile-dialog.png'), fullPage: true });
    await page.getByRole('button', { name: 'Cancel' }).click();

    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto('/app/admin/tax-jurisdictions');
    await expect(
      page.getByRole('heading', {
        name: 'Tax Jurisdictions',
        exact: true,
        level: 4,
      }),
    ).toBeVisible({ timeout: 15000 });
    await assertNoHorizontalOverflow(page, 'billing-admin-tax-masters');

    // 9. Client Portal RBAC boundary check
    const clientCtx = await browser.newContext();
    const clientPage = await clientCtx.newPage();
    await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
    await clientPage.goto('/app/admin/tax-jurisdictions');
    await expect(clientPage.getByText('403 Forbidden')).toBeVisible({ timeout: 15000 });
    await clientPage.goto('/app/billing');
    await expect(clientPage.getByTestId('billing-workbench')).toBeVisible({ timeout: 15000 });
    await expect(clientPage.getByRole('tab', { name: /Billing Periods & Runs/i })).toHaveCount(0);
    await clientCtx.close();
  });

  test('executes cross-country Nepal (NP / NPR / 13% VAT / CBMS) workflow with statutory readiness and pre-connector boundary', async ({ page, request }) => {
    const suffix = (Date.now() + 17).toString().slice(-6);

    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const { accessToken } = await loginResp.json();
    const baseHeaders: Record<string, string> = {
      Authorization: `Bearer ${accessToken}`,
    };

    // Resolve or create a Nepal (NP) facility
    const facListResp = await request.get('/api/v1/facilities', { headers: baseHeaders });
    expect(facListResp.ok()).toBe(true);
    const facList = await facListResp.json();
    const facilities = Array.isArray(facList) ? facList : (facList.items ?? []);
    let npFacility = facilities.find((f: { countryCode?: string; isActive?: boolean }) => f.countryCode === 'NP' && f.isActive !== false);
    if (!npFacility) {
      const createNpFac = await request.post('/api/v1/facilities', {
        headers: baseHeaders,
        data: {
          facilityCode: `NP${suffix}`,
          name: `Kathmandu E2E Hub ${suffix}`,
          countryCode: 'NP',
          timezone: 'Asia/Kathmandu',
          defaultCurrencyCode: 'NPR',
          addressLine1: 'Ring Road 10',
          city: 'Kathmandu',
          postalCode: '44600',
        },
      });
      const createNpFacText = await createNpFac.text();
      expect(createNpFac.ok(), `Create NP Facility HTTP ${createNpFac.status()}: ${createNpFacText}`).toBe(true);
      npFacility = JSON.parse(createNpFacText);
    }
    const npFacilityId: string = npFacility.id;
    const npHeaders: Record<string, string> = {
      ...baseHeaders,
      'X-Facility-Id': npFacilityId,
    };

    // Ensure NP CBMS-mandated LegalEntity (NPR), isolated TaxJurisdiction (NP), and 13% VAT TaxRateRule exist
    const npLeListResp = await request.get('/api/v1/legal-entities?countryCode=NP&isActive=true', { headers: npHeaders });
    const npLeList = npLeListResp.ok() ? await npLeListResp.json() : [];
    const matchedNpLe = npFacility.defaultLegalEntityId
      ? npLeList.find((le: { id: string; isCbmsMandated?: boolean }) => le.id === npFacility.defaultLegalEntityId && le.isCbmsMandated)
      : npLeList.find((le: { isCbmsMandated?: boolean; defaultCurrencyCode?: string }) => le.isCbmsMandated && le.defaultCurrencyCode === 'NPR');
    let npLegalEntityId: string = matchedNpLe?.id;
    if (!npLegalEntityId) {
      const createNpLe = await request.post('/api/v1/legal-entities', {
        headers: npHeaders,
        data: {
          legalCode: `NPLE${suffix}`,
          legalName: `Nepal E2E Logistics Pvt Ltd ${suffix}`,
          countryCode: 'NP',
          taxIdentifierType: 1,
          taxRegistrationNumber: '601234567',
          registeredAddressLine1: 'Thapathali 1',
          registeredCity: 'Kathmandu',
          registeredPostalCode: '44600',
          isCbmsMandated: true,
          iroSoftwarePermitRef: 'IRD-E2E-2083',
          defaultCurrencyCode: 'NPR',
        },
      });
      const createNpLeText = await createNpLe.text();
      expect(createNpLe.ok(), `Create NP LegalEntity HTTP ${createNpLe.status()}: ${createNpLeText}`).toBe(true);
      npLegalEntityId = JSON.parse(createNpLeText).id;
    }

    // Create an isolated TaxJurisdiction for this Nepal E2E run to prevent active-rule overlap conflicts
    const createNpJur = await request.post('/api/v1/tax-jurisdictions', {
      headers: npHeaders,
      data: {
        jurisdictionCode: `NPJUR-${suffix}`,
        name: `Nepal National IRD ${suffix}`,
        countryCode: 'NP',
        jurisdictionLevel: 1,
        taxAuthorityName: 'IRD',
        defaultCurrencyCode: 'NPR',
      },
    });
    const createNpJurText = await createNpJur.text();
    expect(createNpJur.ok(), `Create NP TaxJurisdiction HTTP ${createNpJur.status()}: ${createNpJurText}`).toBe(true);
    const npJurisdictionId: string = JSON.parse(createNpJurText).id;

    const createNpRule = await request.post('/api/v1/tax-rate-rules', {
      headers: npHeaders,
      data: {
        taxJurisdictionId: npJurisdictionId,
        legalEntityId: npLegalEntityId,
        ruleCode: `NPVAT13-${suffix}`,
        ruleName: `Nepal 13% VAT ${suffix}`,
        taxType: 1,
        exemptionTreatment: 1,
        calculationBasis: 1,
        ratePercentage: 13,
        effectiveFromUtc: '2026-01-01T00:00:00Z',
      },
    });
    const createNpRuleText = await createNpRule.text();
    expect(createNpRule.ok(), `Create NP TaxRateRule HTTP ${createNpRule.status()}: ${createNpRuleText}`).toBe(true);

    // Create isolated Nepal client in NPR
    const npCliCode = `NPB${suffix}`;
    const createNpCli = await request.post('/api/v1/clients', {
      headers: npHeaders,
      data: {
        accountCode: npCliCode,
        companyName: `Nepal E2E Client ${suffix}`,
        currency: 'NPR',
      },
    });
    const createNpCliText = await createNpCli.text();
    expect(createNpCli.ok(), `Create NP Client HTTP ${createNpCli.status()}: ${createNpCliText}`).toBe(true);
    const npClient = JSON.parse(createNpCliText);

    // Switch browser active facility to NP facility & open /app/billing
    await page.evaluate((fid) => localStorage.setItem('nexus_active_facility_id', fid), npFacilityId);
    await page.goto('/app/billing');
    await expect(page.getByTestId('billing-workbench')).toBeVisible({ timeout: 15000 });

    await page.locator('#billing-client-search').fill(npCliCode);
    const clientSelect = page.getByTestId('billing-client-select');
    await expect(clientSelect.locator(`option[value="${npClient.id}"]`)).toBeAttached({ timeout: 15000 });
    await clientSelect.selectOption(npClient.id);

    // Verify RateCard currency defaults to NPR for Nepal client
    await page.getByRole('tab', { name: /Rate Cards & Schedules/i }).click();
    await page.getByRole('button', { name: 'New Rate Card' }).click();
    await expect(page.locator('#new-rc-curr')).toHaveValue('NPR');
    const npRcCode = `RC-NP-${suffix}`;
    await page.locator('#new-rc-code').fill(npRcCode);
    await page.locator('#new-rc-name').fill(`Nepal NPR Rate Card ${suffix}`);
    await page.getByRole('button', { name: 'Create', exact: true }).click();
    await expect(page.getByText(npRcCode).first()).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Activate', exact: true }).click();
    await expect(page.getByText('Rate card activated.')).toBeVisible({ timeout: 15000 });
    await page.getByRole('button', { name: 'Add Schedule' }).click();
    await page.getByRole('button', { name: 'Add Schedule' }).last().click();
    await expect(page.getByText('Schedule added.')).toBeVisible({ timeout: 15000 });
    await page.getByRole('button', { name: 'Add Line' }).first().click();
    await page.locator('#line-act').selectOption('1');
    await page.locator('#line-uom').fill('PALLET');
    await page.locator('#line-rate').fill('1000');
    await page.getByRole('button', { name: 'Add Line' }).last().click();
    await expect(page.getByText('Pricing line added.')).toBeVisible({ timeout: 15000 });
    await page.getByRole('button', { name: 'Activate Schedule' }).first().click();
    await expect(page.getByText(/Schedule v\d+ activated/)).toBeVisible({ timeout: 15000 });

    // Create Period -> Seed Activity -> Rate Batch -> Committed Run
    await page.getByRole('tab', { name: /Billing Periods & Runs/i }).click();
    await page.getByRole('button', { name: 'New Billing Period' }).click();
    const npBpCode = `BP-NP-${suffix}`;
    await page.locator('#bp-code').fill(npBpCode);
    await page.locator('#bp-name').fill(`Nepal Period ${suffix}`);
    await page.getByRole('button', { name: 'Create Period' }).click();
    await expect(page.getByText(npBpCode).first()).toBeVisible({ timeout: 15000 });

    const npPeriods = await (await request.get(`/api/v1/billing/periods?clientId=${npClient.id}`, { headers: npHeaders })).json();
    const npPeriod = npPeriods.find((p: { periodCode: string }) => p.periodCode === npBpCode);
    expect(npPeriod?.id).toBeTruthy();

    const npActResp = await request.post('/api/v1/billing/activities', {
      headers: npHeaders,
      data: {
        clientId: npClient.id,
        facilityId: npFacilityId,
        activityType: 1,
        sourceType: 'LiveE2E-NP',
        sourceId: crypto.randomUUID(),
        sourceReference: `ACT-NP-${suffix}`,
        quantity: 2,
        unitOfMeasure: 'PALLET',
        occurredAtUtc: new Date().toISOString(),
        idempotencyKey: `K-NP-${suffix}`,
        description: 'Nepal Inbound Receiving',
        billingPeriodId: npPeriod.id,
      },
    });
    expect(npActResp.ok()).toBe(true);

    await page.getByRole('button', { name: 'Refresh' }).first().click();
    const npRateBatchPromise = page.waitForResponse((r) => r.url().includes('/api/v1/billing/activities/rate-batch') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Rate Batch' }).click();
    const npRateBatchResp = await npRateBatchPromise;
    const npRateBatchText = await npRateBatchResp.text();
    expect(npRateBatchResp.status(), `NP RateBatch HTTP ${npRateBatchResp.status()}: ${npRateBatchText}`).toBe(200);
    await expect(page.getByText(/Batch rating finished: 1 rated/i)).toBeVisible({ timeout: 15000 });

    await page.locator('#run-le').selectOption(npLegalEntityId);
    await page.locator('#run-jur').selectOption(npJurisdictionId);
    await page.getByRole('button', { name: 'Execute Committed Billing Run' }).click();
    const npRunPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/billing/runs') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Execute Committed Run' }).click();
    const npRunResp = await npRunPromise;
    const npRunText = await npRunResp.text();
    expect(npRunResp.status(), `NP CommittedRun HTTP ${npRunResp.status()}: ${npRunText}`).toBe(200);
    await expect(page.getByText(/COMMITTED BILLING RUN COMPLETED/i)).toBeVisible({ timeout: 15000 });

    // Approve & Issue Nepal invoice -> verify 13% VAT (2000 + 260 = 2260 NPR) and CBMS queue entry
    await page.getByRole('tab', { name: /Invoices, Credit Notes & Disputes/i }).click();
    await page.getByRole('button', { name: 'Detail' }).first().click();
    await page.getByRole('button', { name: 'Approve' }).click();
    await expect(page.getByText(/approved and financial snapshot locked/i)).toBeVisible({ timeout: 15000 });
    await page.getByRole('button', { name: 'Issue' }).click();
    await expect(page.getByText(/issued\./i)).toBeVisible({ timeout: 15000 });

    const npInvs = await (await request.get(`/api/v1/invoices?clientId=${npClient.id}`, { headers: npHeaders })).json();
    expect(npInvs.length).toBeGreaterThanOrEqual(1);
    expect(String(npInvs[0].currency).toUpperCase()).toBe('NPR');
    expect(Number(npInvs[0].subtotalAmount)).toBe(2000);
    expect(Number(npInvs[0].taxAmount)).toBe(260);
    expect(Number(npInvs[0].totalAmount)).toBe(2260);

    // CBMS Readiness & Queue verification (pre-connector boundary)
    await page.getByRole('tab', { name: /CBMS Readiness & Queue/i }).click();
    await expect(page.getByText(npInvs[0].invoiceNumber).first()).toBeVisible({ timeout: 15000 });
    await expect(page.getByText('Tax Resolved').first()).toBeVisible({ timeout: 15000 });
    await expect(page.getByRole('button', { name: 'Cancel Entry' })).toHaveCount(0);
    await page.getByRole('button', { name: 'Mark Ready' }).first().click();
    await expect(page.getByRole('button', { name: 'Mark ReadyForDispatch' })).toBeVisible({ timeout: 10000 });
    await page.getByRole('button', { name: 'Mark ReadyForDispatch' }).click();
    await expect(page.getByText(/transitioned to ReadyForDispatch/i)).toBeVisible({ timeout: 15000 });
  });
});
