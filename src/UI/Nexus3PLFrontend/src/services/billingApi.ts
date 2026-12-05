import { apiClient } from './apiClient';
import {
  BillableActivityDto,
  BillingPeriodDto,
  BillingRunResult,
  CbmsQueueEntryDto,
  CbmsReadinessEvaluationDto,
  ClientTaxProfileDto,
  CreateClientTaxProfileRequest,
  CreateTaxJurisdictionRequest,
  CreateTaxRateRuleRequest,
  CreditNoteDto,
  CustomerPaymentDto,
  CustomerStatementDto,
  EffectiveRateLineDto,
  FxConversionResultDto,
  InvoiceDisputeDto,
  InvoiceDto,
  LegalEntityDto,
  PaymentAllocationDto,
  PeriodSpendReconciliationResult,
  RateCardDto,
  RateCardLineDto,
  RateCardScheduleDto,
  RatingBatchResultDto,
  StorageBillingRunResultDto,
  TaxJurisdictionDto,
  TaxRateRuleDto,
  UpdateClientTaxProfileRequest,
  UpdateTaxJurisdictionRequest,
  UpdateTaxRateRuleRequest,
} from '../types/billing';

function buildQuery(params: Record<string, string | number | boolean | null | undefined>): string {
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) {
    if (v !== undefined && v !== null && v !== '') {
      sp.append(k, String(v));
    }
  }
  const qs = sp.toString();
  return qs ? `?${qs}` : '';
}

// ============================================================================
// 1. Tax & Financial Masters (MDM-3.1)
// ============================================================================
export const taxMastersApi = {
  listLegalEntities: (params?: { countryCode?: string; isActive?: boolean }, signal?: AbortSignal) =>
    apiClient<LegalEntityDto[]>(`/api/v1/legal-entities${buildQuery(params ?? {})}`, { signal }),

  listTaxJurisdictions: (params?: { countryCode?: string; isActive?: boolean }, signal?: AbortSignal) =>
    apiClient<TaxJurisdictionDto[]>(`/api/v1/tax-jurisdictions${buildQuery(params ?? {})}`, { signal }),

  createTaxJurisdiction: (body: CreateTaxJurisdictionRequest, signal?: AbortSignal) =>
    apiClient<TaxJurisdictionDto>('/api/v1/tax-jurisdictions', { method: 'POST', body: JSON.stringify(body), signal }),

  updateTaxJurisdiction: (id: string, body: UpdateTaxJurisdictionRequest, signal?: AbortSignal) =>
    apiClient<TaxJurisdictionDto>(`/api/v1/tax-jurisdictions/${id}`, { method: 'PUT', body: JSON.stringify(body), signal }),

  setTaxJurisdictionStatus: (id: string, isActive: boolean, signal?: AbortSignal) =>
    apiClient<TaxJurisdictionDto>(`/api/v1/tax-jurisdictions/${id}/status`, {
      method: 'PATCH',
      body: JSON.stringify({ isActive }),
      signal,
    }),

  deleteTaxJurisdiction: (id: string, signal?: AbortSignal) =>
    apiClient<void>(`/api/v1/tax-jurisdictions/${id}`, { method: 'DELETE', signal }),

  listTaxRateRules: (
    params?: { taxJurisdictionId?: string; legalEntityId?: string; taxType?: string | number; isActive?: boolean },
    signal?: AbortSignal,
  ) => apiClient<TaxRateRuleDto[]>(`/api/v1/tax-rate-rules${buildQuery(params ?? {})}`, { signal }),

  createTaxRateRule: (body: CreateTaxRateRuleRequest, signal?: AbortSignal) =>
    apiClient<TaxRateRuleDto>('/api/v1/tax-rate-rules', { method: 'POST', body: JSON.stringify(body), signal }),

  updateTaxRateRule: (id: string, body: UpdateTaxRateRuleRequest, signal?: AbortSignal) =>
    apiClient<TaxRateRuleDto>(`/api/v1/tax-rate-rules/${id}`, { method: 'PUT', body: JSON.stringify(body), signal }),

  setTaxRateRuleStatus: (id: string, isActive: boolean, signal?: AbortSignal) =>
    apiClient<TaxRateRuleDto>(`/api/v1/tax-rate-rules/${id}/status`, {
      method: 'PATCH',
      body: JSON.stringify({ isActive }),
      signal,
    }),

  deleteTaxRateRule: (id: string, signal?: AbortSignal) =>
    apiClient<void>(`/api/v1/tax-rate-rules/${id}`, { method: 'DELETE', signal }),

  listClientTaxProfiles: (
    params?: { clientId?: string; taxJurisdictionId?: string; isActive?: boolean },
    signal?: AbortSignal,
  ) => apiClient<ClientTaxProfileDto[]>(`/api/v1/client-tax-profiles${buildQuery(params ?? {})}`, { signal }),

  createClientTaxProfile: (body: CreateClientTaxProfileRequest, signal?: AbortSignal) =>
    apiClient<ClientTaxProfileDto>('/api/v1/client-tax-profiles', { method: 'POST', body: JSON.stringify(body), signal }),

  updateClientTaxProfile: (id: string, body: UpdateClientTaxProfileRequest, signal?: AbortSignal) =>
    apiClient<ClientTaxProfileDto>(`/api/v1/client-tax-profiles/${id}`, { method: 'PUT', body: JSON.stringify(body), signal }),

  setClientTaxProfileStatus: (id: string, isActive: boolean, signal?: AbortSignal) =>
    apiClient<ClientTaxProfileDto>(`/api/v1/client-tax-profiles/${id}/status`, {
      method: 'PATCH',
      body: JSON.stringify({ isActive }),
      signal,
    }),

  deleteClientTaxProfile: (id: string, signal?: AbortSignal) =>
    apiClient<void>(`/api/v1/client-tax-profiles/${id}`, { method: 'DELETE', signal }),

  convertFx: (
    body: {
      amount: number;
      fromCurrencyCode: string;
      toCurrencyCode: string;
      effectiveDateUtc: string;
      rateType?: number;
      valuationMode?: number;
    },
    signal?: AbortSignal,
  ) => apiClient<FxConversionResultDto>('/api/v1/fx-rates/convert', { method: 'POST', body: JSON.stringify(body), signal }),
};

// ============================================================================
// 2. Rate Cards & Schedules (MDM-3.3)
// ============================================================================
export const rateCardsApi = {
  list: (
    params: { clientId?: string | null; facilityId?: string | null; status?: string | number; currency?: string },
    signal?: AbortSignal,
  ) => apiClient<RateCardDto[]>(`/api/v1/rate-cards${buildQuery(params)}`, { signal }),

  getById: (id: string, signal?: AbortSignal) =>
    apiClient<RateCardDto>(`/api/v1/rate-cards/${id}`, { signal }),

  create: (
    body: {
      clientId: string;
      rateCardCode: string;
      name: string;
      currency: string;
      defaultFacilityId?: string | null;
      description?: string | null;
    },
    signal?: AbortSignal,
  ) => apiClient<RateCardDto>('/api/v1/rate-cards', { method: 'POST', body: JSON.stringify(body), signal }),

  activate: (id: string, signal?: AbortSignal) =>
    apiClient<RateCardDto>(`/api/v1/rate-cards/${id}/activate`, { method: 'POST', signal }),

  supercede: (id: string, signal?: AbortSignal) =>
    apiClient<RateCardDto>(`/api/v1/rate-cards/${id}/supercede`, { method: 'POST', signal }),

  archive: (id: string, signal?: AbortSignal) =>
    apiClient<RateCardDto>(`/api/v1/rate-cards/${id}/archive`, { method: 'POST', signal }),

  addSchedule: (
    rateCardId: string,
    body: {
      facilityId?: string | null;
      effectiveFromUtc: string;
      effectiveToUtc?: string | null;
      minimumMonthlySpend?: number | null;
      notes?: string | null;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<RateCardScheduleDto>(`/api/v1/rate-cards/${rateCardId}/schedules`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  addLine: (
    rateCardId: string,
    scheduleId: string,
    body: {
      activityType: number;
      unitOfMeasure: string;
      rateModel: number;
      tierModel: number;
      baseRate: number;
      minimumCharge?: number | null;
      tiers?: Array<{ tierIndex: number; minQuantity: number; maxQuantity?: number | null; unitPrice: number }>;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<RateCardLineDto>(`/api/v1/rate-cards/${rateCardId}/schedules/${scheduleId}/lines`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  activateSchedule: (rateCardId: string, scheduleId: string, signal?: AbortSignal) =>
    apiClient<RateCardScheduleDto>(`/api/v1/rate-cards/${rateCardId}/schedules/${scheduleId}/activate`, {
      method: 'POST',
      signal,
    }),

  expireSchedule: (rateCardId: string, scheduleId: string, expiredAtUtc: string, signal?: AbortSignal) =>
    apiClient<RateCardScheduleDto>(`/api/v1/rate-cards/${rateCardId}/schedules/${scheduleId}/expire`, {
      method: 'POST',
      body: JSON.stringify({ expiredAtUtc }),
      signal,
    }),

  supercedeSchedule: (rateCardId: string, scheduleId: string, supercededAtUtc?: string | null, signal?: AbortSignal) =>
    apiClient<RateCardScheduleDto>(`/api/v1/rate-cards/${rateCardId}/schedules/${scheduleId}/supercede`, {
      method: 'POST',
      body: JSON.stringify({ supercededAtUtc: supercededAtUtc ?? null }),
      signal,
    }),

  archiveSchedule: (rateCardId: string, scheduleId: string, signal?: AbortSignal) =>
    apiClient<RateCardScheduleDto>(`/api/v1/rate-cards/${rateCardId}/schedules/${scheduleId}/archive`, {
      method: 'POST',
      signal,
    }),

  getEffectiveSchedule: (
    params: {
      clientId?: string | null;
      facilityId?: string | null;
      occurredAtUtc?: string;
      currency?: string;
      requireFacilitySpecific?: boolean;
    },
    signal?: AbortSignal,
  ) => apiClient<RateCardScheduleDto>(`/api/v1/rate-cards/effective-schedule${buildQuery(params)}`, { signal }),

  getEffectiveRate: (
    params: {
      activityType: string | number;
      clientId?: string | null;
      facilityId?: string | null;
      occurredAtUtc?: string;
      currency?: string;
      requireFacilitySpecific?: boolean;
    },
    signal?: AbortSignal,
  ) => apiClient<EffectiveRateLineDto>(`/api/v1/rate-cards/effective-rate${buildQuery(params)}`, { signal }),
};

// ============================================================================
// 3. Billing Periods, Activities & Runs (MDM-3.3)
// ============================================================================
export const billingApi = {
  listPeriods: (params: { clientId?: string | null; status?: string | number }, signal?: AbortSignal) =>
    apiClient<BillingPeriodDto[]>(`/api/v1/billing/periods${buildQuery(params)}`, { signal }),

  createPeriod: (
    body: {
      clientId: string;
      facilityId?: string | null;
      periodCode: string;
      name: string;
      startDateUtc: string;
      endDateUtc: string;
      frequency?: number;
      notes?: string | null;
    },
    signal?: AbortSignal,
  ) => apiClient<BillingPeriodDto>('/api/v1/billing/periods', { method: 'POST', body: JSON.stringify(body), signal }),

  lockPeriod: (periodId: string, signal?: AbortSignal) =>
    apiClient<BillingPeriodDto>(`/api/v1/billing/periods/${periodId}/lock`, { method: 'POST', signal }),

  reopenPeriod: (periodId: string, signal?: AbortSignal) =>
    apiClient<BillingPeriodDto>(`/api/v1/billing/periods/${periodId}/reopen`, { method: 'POST', signal }),

  closePeriod: (periodId: string, signal?: AbortSignal) =>
    apiClient<BillingPeriodDto>(`/api/v1/billing/periods/${periodId}/close`, { method: 'POST', signal }),

  reconcileSpend: (
    periodId: string,
    body?: { clientId?: string | null; facilityId?: string | null },
    signal?: AbortSignal,
  ) =>
    apiClient<PeriodSpendReconciliationResult>(`/api/v1/billing/periods/${periodId}/reconcile-spend`, {
      method: 'POST',
      body: JSON.stringify(body ?? {}),
      signal,
    }),

  listActivities: (
    params: {
      clientId?: string | null;
      periodId?: string | null;
      facilityId?: string | null;
      status?: string | number;
    },
    signal?: AbortSignal,
  ) => apiClient<BillableActivityDto[]>(`/api/v1/billing/activities${buildQuery(params)}`, { signal }),

  listUnratedActivities: (params: { clientId?: string | null; periodId?: string | null }, signal?: AbortSignal) =>
    apiClient<BillableActivityDto[]>(`/api/v1/billing/activities/unrated${buildQuery(params)}`, { signal }),

  rateActivity: (activityId: string, signal?: AbortSignal) =>
    apiClient<BillableActivityDto>(`/api/v1/billing/activities/${activityId}/rate`, { method: 'POST', signal }),

  rateBatch: (
    body: { clientId: string; facilityId?: string | null; billingPeriodId?: string | null },
    signal?: AbortSignal,
  ) =>
    apiClient<RatingBatchResultDto>('/api/v1/billing/activities/rate-batch', {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  rateStorageSnapshot: (snapshotId: string, signal?: AbortSignal) =>
    apiClient<StorageBillingRunResultDto>(`/api/v1/billing/storage/snapshots/${snapshotId}/rate`, {
      method: 'POST',
      signal,
    }),

  previewRun: (
    body: {
      clientId: string;
      billingPeriodId: string;
      facilityId?: string | null;
      consolidateByFacility?: boolean;
      paymentTermsDays?: number;
      legalEntityId?: string | null;
      taxJurisdictionId?: string | null;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<BillingRunResult>('/api/v1/billing/runs/preview', {
      method: 'POST',
      body: JSON.stringify({ ...body, dryRun: true, taxRate: 0 }),
      signal,
    }),

  executeRun: (
    body: {
      clientId: string;
      billingPeriodId: string;
      facilityId?: string | null;
      consolidateByFacility?: boolean;
      paymentTermsDays?: number;
      legalEntityId?: string | null;
      taxJurisdictionId?: string | null;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<BillingRunResult>('/api/v1/billing/runs', {
      method: 'POST',
      body: JSON.stringify({ ...body, dryRun: false, taxRate: 0 }),
      signal,
    }),
};

// ============================================================================
// 4. Invoices, Credit Notes & Disputes (MDM-3.4)
// ============================================================================
export const invoicesApi = {
  list: (
    params: {
      clientId?: string | null;
      facilityId?: string | null;
      billingPeriodId?: string | null;
      status?: string | number;
      page?: number;
      pageSize?: number;
    },
    signal?: AbortSignal,
  ) => apiClient<InvoiceDto[]>(`/api/v1/invoices${buildQuery(params)}`, { signal }),

  getById: (invoiceId: string, signal?: AbortSignal) =>
    apiClient<InvoiceDto>(`/api/v1/invoices/${invoiceId}`, { signal }),

  approve: (invoiceId: string, signal?: AbortSignal) =>
    apiClient<InvoiceDto>(`/api/v1/invoices/${invoiceId}/approve`, { method: 'POST', signal }),

  issue: (invoiceId: string, signal?: AbortSignal) =>
    apiClient<InvoiceDto>(`/api/v1/invoices/${invoiceId}/issue`, { method: 'POST', signal }),

  void: (invoiceId: string, body: { reason: string; replacementInvoiceId?: string | null }, signal?: AbortSignal) =>
    apiClient<InvoiceDto>(`/api/v1/invoices/${invoiceId}/void`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  listCreditNotes: (
    params: {
      clientId?: string | null;
      facilityId?: string | null;
      originalInvoiceId?: string | null;
      status?: string | number;
      page?: number;
      pageSize?: number;
    },
    signal?: AbortSignal,
  ) => apiClient<CreditNoteDto[]>(`/api/v1/invoices/credit-notes${buildQuery(params)}`, { signal }),

  createCreditNote: (
    invoiceId: string,
    body: {
      reason: string;
      issueDate?: string | null;
      disputeId?: string | null;
      lines: Array<{
        originalInvoiceLineId?: string | null;
        description: string;
        quantity: number;
        unitPrice: number;
        totalAmount: number;
      }>;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<CreditNoteDto>(`/api/v1/invoices/${invoiceId}/credit-notes`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  issueCreditNote: (creditNoteId: string, signal?: AbortSignal) =>
    apiClient<CreditNoteDto>(`/api/v1/invoices/credit-notes/${creditNoteId}/issue`, { method: 'POST', signal }),

  applyCreditNote: (creditNoteId: string, body: { invoiceId: string; amount: number }, signal?: AbortSignal) =>
    apiClient<CreditNoteDto>(`/api/v1/invoices/credit-notes/${creditNoteId}/apply`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  voidCreditNote: (creditNoteId: string, reason: string, signal?: AbortSignal) =>
    apiClient<CreditNoteDto>(`/api/v1/invoices/credit-notes/${creditNoteId}/void`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
      signal,
    }),

  listDisputes: (invoiceId: string, params?: { status?: string | number; page?: number; pageSize?: number }, signal?: AbortSignal) =>
    apiClient<InvoiceDisputeDto[]>(`/api/v1/invoices/${invoiceId}/disputes${buildQuery(params ?? {})}`, { signal }),

  submitDispute: (
    invoiceId: string,
    body: { reasonCode: number; reasonDescription: string; disputedAmount: number; invoiceLineId?: string | null },
    signal?: AbortSignal,
  ) =>
    apiClient<InvoiceDisputeDto>(`/api/v1/invoices/${invoiceId}/disputes`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  reviewDispute: (disputeId: string, reviewNotes?: string, signal?: AbortSignal) =>
    apiClient<InvoiceDisputeDto>(`/api/v1/invoices/disputes/${disputeId}/review`, {
      method: 'POST',
      body: JSON.stringify({ reviewNotes }),
      signal,
    }),

  resolveDispute: (
    disputeId: string,
    body: { accept: boolean; resolutionNotes?: string; approvedCreditAmount?: number | null },
    signal?: AbortSignal,
  ) =>
    apiClient<InvoiceDisputeDto>(`/api/v1/invoices/disputes/${disputeId}/resolve`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),
};

// ============================================================================
// 5. Payments & Accounts Receivable (MDM-3.4)
// ============================================================================
export const paymentsApi = {
  list: (
    params: { clientId?: string | null; currency?: string; isReversed?: boolean; page?: number; pageSize?: number },
    signal?: AbortSignal,
  ) => apiClient<CustomerPaymentDto[]>(`/api/v1/payments${buildQuery(params)}`, { signal }),

  getById: (paymentId: string, signal?: AbortSignal) =>
    apiClient<CustomerPaymentDto>(`/api/v1/payments/${paymentId}`, { signal }),

  record: (
    body: {
      clientId: string;
      paymentReference: string;
      totalAmount: number;
      paymentMethod: number;
      paymentDate?: string | null;
      currency: string;
      notes?: string | null;
      autoAllocate: boolean;
      idempotencyKey?: string | null;
    },
    signal?: AbortSignal,
  ) => apiClient<CustomerPaymentDto>('/api/v1/payments', { method: 'POST', body: JSON.stringify(body), signal }),

  allocate: (paymentId: string, body: { invoiceId: string; amount: number; notes?: string | null }, signal?: AbortSignal) =>
    apiClient<PaymentAllocationDto>(`/api/v1/payments/${paymentId}/allocate`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  reverse: (paymentId: string, reason: string, signal?: AbortSignal) =>
    apiClient<CustomerPaymentDto>(`/api/v1/payments/${paymentId}/reverse`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
      signal,
    }),

  getStatement: (
    params: { clientId?: string | null; asOfDate?: string; currency: string },
    signal?: AbortSignal,
  ) => apiClient<CustomerStatementDto>(`/api/v1/payments/statements${buildQuery(params)}`, { signal }),
};

// ============================================================================
// 6. CBMS Readiness & Statutory Queue (MDM-3.5)
// ============================================================================
export const cbmsApi = {
  evaluateInvoiceReadiness: (invoiceId: string, signal?: AbortSignal) =>
    apiClient<CbmsReadinessEvaluationDto>(`/api/v1/cbms/readiness/invoices/${invoiceId}`, { signal }),

  evaluateCreditNoteReadiness: (creditNoteId: string, signal?: AbortSignal) =>
    apiClient<CbmsReadinessEvaluationDto>(`/api/v1/cbms/readiness/credit-notes/${creditNoteId}`, { signal }),

  listQueue: (
    params: {
      clientId?: string | null;
      facilityId?: string | null;
      documentType?: string | number;
      status?: string | number;
      page?: number;
      pageSize?: number;
    },
    signal?: AbortSignal,
  ) => apiClient<CbmsQueueEntryDto[]>(`/api/v1/cbms/queue${buildQuery(params)}`, { signal }),

  getQueueEntryById: (queueEntryId: string, signal?: AbortSignal) =>
    apiClient<CbmsQueueEntryDto>(`/api/v1/cbms/queue/${queueEntryId}`, { signal }),

  markReady: (queueEntryId: string, notes?: string | null, signal?: AbortSignal) =>
    apiClient<CbmsQueueEntryDto>(`/api/v1/cbms/queue/${queueEntryId}/ready`, {
      method: 'POST',
      body: JSON.stringify({ notes: notes || null }),
      signal,
    }),

  placeOnHold: (queueEntryId: string, reason: string, signal?: AbortSignal) =>
    apiClient<CbmsQueueEntryDto>(`/api/v1/cbms/queue/${queueEntryId}/hold`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
      signal,
    }),

  cancel: (queueEntryId: string, reason: string, signal?: AbortSignal) =>
    apiClient<CbmsQueueEntryDto>(`/api/v1/cbms/queue/${queueEntryId}/cancel`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
      signal,
    }),

  recover: (queueEntryId: string, reason: string, signal?: AbortSignal) =>
    apiClient<CbmsQueueEntryDto>(`/api/v1/cbms/queue/${queueEntryId}/recover`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
      signal,
    }),

  reconcileInvoice: (invoiceId: string, signal?: AbortSignal) =>
    apiClient<CbmsQueueEntryDto | null>(`/api/v1/cbms/reconcile/invoices/${invoiceId}`, { method: 'POST', signal }),

  reconcileCreditNote: (creditNoteId: string, signal?: AbortSignal) =>
    apiClient<CbmsQueueEntryDto | null>(`/api/v1/cbms/reconcile/credit-notes/${creditNoteId}`, { method: 'POST', signal }),
};
