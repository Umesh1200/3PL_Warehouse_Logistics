// ============================================================================
// MDM-3.1 — MDM-3.5 Commercial Billing, Tax, AR & CBMS Typed Contracts
// ============================================================================

export type TaxIdentifierType = 'PAN' | 'VAT' | 'EIN' | 'TIN' | 'Other' | number;
export type TaxExemptionStatus = 'Taxable' | 'ZeroRated' | 'Exempt' | number;
export type TaxJurisdictionLevel = 'National' | 'StateOrProvince' | 'Municipal' | number;
export type TaxType = 'VAT' | 'GST' | 'SalesTax' | 'ServiceTax' | 'Withholding' | number;
export type TaxCalculationBasis = 'NetAmount' | 'GrossAmount' | 'PerUnit' | number;
export type FxRateSourceAuthority = 'NRB' | 'FederalReserve' | 'ECB' | 'ManualApproved' | number;
export type FxRateApprovalStatus = 'Draft' | 'VerifiedApproved' | 'Superseded' | 'Voided' | number;
export type FxRateType = 'Buy' | 'Sell' | 'Mid' | number;
export type FxValuationMode = 'HistoricalAsKnown' | 'LatestApproved' | number;

export type RateCardStatus = 'Draft' | 'Active' | 'Superceded' | 'Archived' | number;
export type BillableActivityType =
  | 'InboundReceiving'
  | 'InboundInspection'
  | 'Putaway'
  | 'CrossDock'
  | 'OrderProcessing'
  | 'PickLine'
  | 'PickUnit'
  | 'PackingCarton'
  | 'PackagingMaterial'
  | 'ShippingHandling'
  | 'CarrierFreight'
  | 'ReturnProcessing'
  | 'ReturnInspection'
  | 'Restocking'
  | 'StoragePalletDay'
  | 'StorageCartonDay'
  | 'StorageCbmDay'
  | 'SpecialHandling'
  | 'KittingAndAssembly'
  | 'CustomVas'
  | number;
export type RateModelType = 'PerUnit' | 'FlatFee' | 'TieredVolume' | 'MinimumSpend' | number;
export type PricingTierCalculationModel = 'Graduated' | 'VolumeAllUnits' | number;
export type BillingPeriodStatus = 'Open' | 'Locked' | 'Closed' | 'Invoiced' | number;
export type BillingFrequency = 'Weekly' | 'BiWeekly' | 'Monthly' | 'Quarterly' | number;
export type BillableActivityStatus = 'PendingRating' | 'Rated' | 'Invoiced' | 'Waived' | number;

export type InvoiceStatus = 'Draft' | 'Approved' | 'Issued' | 'Paid' | 'PartiallyPaid' | 'Disputed' | 'Voided' | number;
export type CreditNoteStatus = 'Draft' | 'Issued' | 'Applied' | 'Voided' | number;
export type DisputeStatus = 'Submitted' | 'UnderReview' | 'Accepted' | 'Rejected' | 'Resolved' | number;
export type DisputeReasonCode =
  | 'PricingError'
  | 'QuantityDiscrepancy'
  | 'DamagedGoods'
  | 'LateDelivery'
  | 'DuplicateCharge'
  | 'UnauthorizedAccessorial'
  | 'ServiceDispute'
  | 'Other'
  | number;
export type PaymentMethod =
  | 'WireTransfer'
  | 'Ach'
  | 'CreditCard'
  | 'Check'
  | 'ElectronicFundsTransfer'
  | 'Other'
  | number;

export type CbmsDocumentType = 'Invoice' | 'CreditNote' | number;
export type CbmsQueueStatus = 'QueuedPendingConnector' | 'ReadyForDispatch' | 'OnHold' | 'Cancelled' | number;
export type CbmsReadinessStatus = 'NotApplicable' | 'Ready' | 'Incomplete' | number;

// --- Tax & Financial Masters (MDM-3.1) ---

export interface LegalEntityDto {
  id: string;
  legalCode: string;
  legalName: string;
  registrationNumber?: string | null;
  countryCode: string;
  taxIdentifierType: TaxIdentifierType;
  taxRegistrationNumber: string;
  registeredAddressLine1: string;
  registeredAddressLine2?: string | null;
  registeredCity: string;
  registeredStateOrProvince?: string | null;
  registeredPostalCode?: string | null;
  isCbmsMandated: boolean;
  iroSoftwarePermitRef?: string | null;
  defaultCurrencyCode: string;
  configRevision: number;
  isActive: boolean;
  createdAt: string;
  updatedAt?: string | null;
}

export interface TaxJurisdictionDto {
  id: string;
  jurisdictionCode: string;
  name: string;
  countryCode: string;
  administrativeDivisionId?: string | null;
  jurisdictionLevel: TaxJurisdictionLevel;
  taxAuthorityName?: string | null;
  defaultCurrencyCode: string;
  configRevision: number;
  isActive: boolean;
  createdAt: string;
  updatedAt?: string | null;
}

export interface CreateTaxJurisdictionRequest {
  jurisdictionCode: string;
  name: string;
  countryCode: string;
  administrativeDivisionId?: string | null;
  jurisdictionLevel: number;
  taxAuthorityName?: string | null;
  defaultCurrencyCode: string;
}

export interface UpdateTaxJurisdictionRequest extends CreateTaxJurisdictionRequest {
  expectedConfigRevision?: number | null;
}

export interface TaxRateRuleDto {
  id: string;
  taxJurisdictionId: string;
  legalEntityId?: string | null;
  ruleCode: string;
  ruleName: string;
  taxType: TaxType;
  exemptionTreatment: TaxExemptionStatus;
  calculationBasis: TaxCalculationBasis;
  ratePercentage: number;
  applicableActivityCategory?: string | null;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  statutoryReference?: string | null;
  configRevision: number;
  isActive: boolean;
  createdAt: string;
  updatedAt?: string | null;
}

export interface CreateTaxRateRuleRequest {
  taxJurisdictionId: string;
  legalEntityId?: string | null;
  ruleCode: string;
  ruleName: string;
  taxType: number;
  exemptionTreatment: number;
  calculationBasis: number;
  ratePercentage: number;
  applicableActivityCategory?: string | null;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  statutoryReference?: string | null;
}

export interface UpdateTaxRateRuleRequest extends CreateTaxRateRuleRequest {
  expectedConfigRevision?: number | null;
}

export interface ClientTaxProfileDto {
  id: string;
  clientId: string;
  taxJurisdictionId: string;
  countryCode: string;
  taxIdentifierType: TaxIdentifierType;
  taxRegistrationNumber?: string | null;
  exemptionStatus: TaxExemptionStatus;
  exemptionCertificateNumber?: string | null;
  exemptionCertificateExpiresAtUtc?: string | null;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  isDefaultForJurisdiction: boolean;
  configRevision: number;
  isActive: boolean;
  createdAt: string;
  updatedAt?: string | null;
}

export interface CreateClientTaxProfileRequest {
  clientId: string;
  taxJurisdictionId: string;
  countryCode: string;
  taxIdentifierType: number;
  taxRegistrationNumber?: string | null;
  exemptionStatus: number;
  exemptionCertificateNumber?: string | null;
  exemptionCertificateExpiresAtUtc?: string | null;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  isDefaultForJurisdiction: boolean;
}

export interface UpdateClientTaxProfileRequest {
  taxJurisdictionId: string;
  countryCode: string;
  taxIdentifierType: number;
  taxRegistrationNumber?: string | null;
  exemptionStatus: number;
  exemptionCertificateNumber?: string | null;
  exemptionCertificateExpiresAtUtc?: string | null;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  isDefaultForJurisdiction: boolean;
  expectedConfigRevision?: number | null;
}

export interface FxConversionResultDto {
  sourceAmount: number;
  fromCurrencyCode: string;
  convertedAmount: number;
  toCurrencyCode: string;
  targetMinorUnits: number;
  rateType: FxRateType;
  unitMultiplier: number;
  quotedRate: number;
  effectiveUnitRate: number;
  sourceAuthority: string;
  bulletinVersion: string;
  benchmarkSeriesId?: string | null;
  integrityHash?: string | null;
  effectiveDateUtc: string;
  publishedAtUtc: string;
  resolvedFromDatabase: boolean;
  valuationMode: FxValuationMode;
  approvedAtUtc?: string | null;
  sourceRecordId?: string | null;
}

// --- Rate Cards & Billing (MDM-3.3) ---

export interface RateCardTierDto {
  id: string;
  tierIndex: number;
  minQuantity: number;
  maxQuantity?: number | null;
  unitPrice: number;
}

export interface RateCardLineDto {
  id: string;
  rateCardScheduleId: string;
  activityType: BillableActivityType;
  unitOfMeasure: string;
  rateModel: RateModelType;
  tierModel: PricingTierCalculationModel;
  baseRate: number;
  minimumCharge?: number | null;
  tiers: RateCardTierDto[];
}

export interface RateCardScheduleDto {
  id: string;
  clientId: string;
  rateCardId: string;
  facilityId?: string | null;
  version: number;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  status: RateCardStatus;
  minimumMonthlySpend?: number | null;
  currency: string;
  notes?: string | null;
  lines: RateCardLineDto[];
}

export interface RateCardDto {
  id: string;
  clientId: string;
  rateCardCode: string;
  name: string;
  description?: string | null;
  currency: string;
  status: RateCardStatus;
  defaultFacilityId?: string | null;
  createdAt: string;
  updatedAt?: string | null;
  schedules: RateCardScheduleDto[];
}

export interface EffectiveRateLineDto {
  schedule: RateCardScheduleDto;
  line: RateCardLineDto;
}

export interface BillingPeriodDto {
  id: string;
  clientId: string;
  facilityId?: string | null;
  periodCode: string;
  name: string;
  startDateUtc: string;
  endDateUtc: string;
  status: BillingPeriodStatus;
  frequency: BillingFrequency;
  lockedAtUtc?: string | null;
  closedAtUtc?: string | null;
  invoicedAtUtc?: string | null;
  activityCount: number;
  notes?: string | null;
}

export interface BillableActivityDto {
  id: string;
  clientId: string;
  facilityId: string;
  billingPeriodId?: string | null;
  activityType: BillableActivityType;
  status: BillableActivityStatus;
  sourceType: string;
  sourceId: string;
  sourceReference: string;
  quantity: number;
  unitOfMeasure: string;
  unitPrice?: number | null;
  totalAmount?: number | null;
  currency: string;
  rateCardId?: string | null;
  rateCardTierId?: string | null;
  rateCardVersion?: number | null;
  ratedAtUtc?: string | null;
  invoiceId?: string | null;
  idempotencyKey: string;
  occurredAtUtc: string;
  description: string;
}

export interface RatingBatchResultDto {
  totalActivitiesFound: number;
  successfullyRatedCount: number;
  skippedCount: number;
  missingRateCount: number;
  totalRatedAmount: number;
  ratedActivityIds: string[];
  missingRateDetails: Array<{
    activityId: string;
    activityType: string;
    facilityId: string;
    occurredAtUtc: string;
    reason: string;
  }>;
}

export interface StorageBillingRunResultDto {
  snapshotId: string;
  clientId: string;
  facilityId: string;
  snapshotDate: string;
  totalBillablePalletDays: number;
  totalBillableCartonDays: number;
  totalBillableCbmDays: number;
  totalStorageAmount: number;
  currency: string;
  createdActivityIds: string[];
  appliedChargesSummary: string[];
}

export interface PeriodSpendReconciliationResult {
  billingPeriodId: string;
  clientId: string;
  facilityId?: string | null;
  contractualMinimumSpend: number;
  actualPeriodSpend: number;
  shortfallAmount: number;
  shortfallCharged: boolean;
  shortfallActivityId?: string | null;
  currency: string;
  summaryMessage: string;
}

export interface InvoiceSummaryDto {
  invoiceId: string;
  invoiceNumber: string;
  currency: string;
  facilityId?: string | null;
  subtotalAmount: number;
  taxAmount: number;
  totalAmount: number;
  linesCount: number;
}

export interface BillingRunResult {
  billingPeriodId: string;
  clientId: string;
  isSuccess: boolean;
  dryRun: boolean;
  invoicesCreatedCount: number;
  totalActivitiesInvoicedCount: number;
  totalInvoicedAmount: number;
  invoiceSummaries: InvoiceSummaryDto[];
  errorMessage?: string | null;
}

// --- Invoices, Credit Notes, Disputes & Payments (MDM-3.4) ---

export interface InvoiceLineDto {
  id: string;
  invoiceId: string;
  lineNumber: number;
  chargeCategory: string | number;
  description: string;
  quantity: number;
  unitOfMeasure: string;
  unitPrice: number;
  totalAmount: number;
  billableActivityId?: string | null;
  activityType?: BillableActivityType | null;
  facilityId?: string | null;
  metadataJson?: string | null;
}

export interface InvoiceDto {
  id: string;
  clientId: string;
  facilityId?: string | null;
  billingPeriodId: string;
  invoiceNumber: string;
  status: InvoiceStatus;
  invoiceDate: string;
  dueDate: string;
  paymentTermsDays: number;
  currency: string;
  subtotalAmount: number;
  taxRate: number;
  taxAmount: number;
  totalAmount: number;
  paidAmount: number;
  creditedAmount: number;
  outstandingBalance: number;
  approvedAtUtc?: string | null;
  approvedByUserId?: string | null;
  issuedAtUtc?: string | null;
  issuedByUserId?: string | null;
  voidedAtUtc?: string | null;
  voidedByUserId?: string | null;
  voidReason?: string | null;
  replacementInvoiceId?: string | null;
  notes?: string | null;
  lines: InvoiceLineDto[];
}

export interface CreditNoteDto {
  id: string;
  clientId: string;
  originalInvoiceId: string;
  disputeId?: string | null;
  creditNoteNumber: string;
  status: CreditNoteStatus;
  issueDate: string;
  currency: string;
  totalAmount: number;
  allocatedAmount: number;
  unallocatedAmount: number;
  reason: string;
  voidReason?: string | null;
}

export interface InvoiceDisputeDto {
  id: string;
  clientId: string;
  invoiceId: string;
  invoiceLineId?: string | null;
  disputeReference: string;
  disputedAmount: number;
  status: DisputeStatus;
  reasonCode: DisputeReasonCode;
  reasonDescription: string;
  submittedAtUtc: string;
  reviewedAtUtc?: string | null;
  reviewNotes?: string | null;
  resolvedAtUtc?: string | null;
  resolutionNotes?: string | null;
  approvedCreditAmount?: number | null;
  creditNoteId?: string | null;
}

export interface PaymentAllocationDto {
  id: string;
  customerPaymentId: string;
  invoiceId: string;
  allocatedAmount: number;
  allocatedAtUtc: string;
  isReversed: boolean;
}

export interface CustomerPaymentDto {
  id: string;
  clientId: string;
  paymentReference: string;
  paymentDate: string;
  paymentMethod: PaymentMethod;
  currency: string;
  totalAmount: number;
  allocatedAmount: number;
  unallocatedAmount: number;
  isReversed: boolean;
  reversalReason?: string | null;
  allocations: PaymentAllocationDto[];
}

export interface CustomerStatementAgingDto {
  current: number;
  days1To30: number;
  days31To60: number;
  days61To90: number;
  daysOver90: number;
  totalOutstanding: number;
}

export interface CustomerStatementTransactionDto {
  transactionDate: string;
  transactionType: string;
  referenceNumber: string;
  description: string;
  amount: number;
  paidOrApplied: number;
  balanceRemaining: number;
}

export interface CustomerStatementDto {
  clientId: string;
  clientAccountCode: string;
  clientCompanyName: string;
  asOfDateUtc: string;
  currency: string;
  totalInvoiced: number;
  totalPaid: number;
  totalCredited: number;
  totalOutstandingBalance: number;
  aging: CustomerStatementAgingDto;
  transactions: CustomerStatementTransactionDto[];
  totalUnallocatedCredits: number;
  netCustomerBalance: number;
}

// --- CBMS Readiness & Statutory Queue (MDM-3.5) ---

export interface CbmsReadinessEvaluationDto {
  documentType: CbmsDocumentType;
  documentId: string;
  documentNumber: string;
  isCbmsMandated: boolean;
  readinessStatus: CbmsReadinessStatus;
  legalEntityId?: string | null;
  sellerCountryCode?: string | null;
  sellerPan?: string | null;
  iroSoftwarePermitRef?: string | null;
  fiscalYearLabel?: string | null;
  missingRequirements: string[];
  snapshotRequirementsMissing?: string[] | null;
  connectorPrerequisitesMissing?: string[] | null;
  isTaxBreakdownResolved?: boolean | null;
  taxBreakdownStatus?: string | null;
}

export interface CbmsQueueAuditLogDto {
  id: string;
  fromStatus?: CbmsQueueStatus | null;
  toStatus: CbmsQueueStatus;
  action: string;
  reason?: string | null;
  actorUserId: string;
  occurredAtUtc: string;
}

export interface CbmsQueueEntryDto {
  id: string;
  clientId: string;
  facilityId?: string | null;
  legalEntityId: string;
  documentType: CbmsDocumentType;
  documentId: string;
  documentNumber: string;
  fiscalYearLabel: string;
  sellerPanSnapshot: string;
  iroSoftwarePermitRefSnapshot: string;
  buyerNameSnapshot: string;
  buyerTaxNumberSnapshot?: string | null;
  currency: string;
  subtotalAmount?: number | null;
  taxAmount?: number | null;
  totalAmount: number;
  payloadHashSha256: string;
  status: CbmsQueueStatus;
  statusReason?: string | null;
  queuedAtUtc: string;
  queuedByUserId: string;
  lastTransitionAtUtc: string;
  lastTransitionByUserId: string;
  canonicalPayloadJson?: string | null;
  auditLogs?: CbmsQueueAuditLogDto[] | null;
  isTaxBreakdownResolved: boolean;
  taxBreakdownStatus: string;
}
