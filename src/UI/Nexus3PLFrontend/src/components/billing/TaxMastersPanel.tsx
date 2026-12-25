import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { useRouter } from '../../context/RouterContext';
import { taxMastersApi } from '../../services/billingApi';
import {
  ClientTaxProfileDto,
  FxConversionResultDto,
  LegalEntityDto,
  TaxJurisdictionDto,
  TaxRateRuleDto,
} from '../../types/billing';
import { formatBillingApiError, formatNullableMoney, formatUtcDate, isAbortError } from '../../utils/billingFormatters';
import { BillingAlert, BillingStatusBadge, useScopeGuard, useSingleFlight } from './BillingShared';
import { Modal } from '../common/Modal';

export type TaxMastersSection = 'jurisdictions' | 'rules' | 'profiles' | 'fx-converter';

interface TaxMastersPanelProps {
  clientId: string | null;
  scopeGeneration: number;
  initialSection?: TaxMastersSection;
  singleSectionMode?: boolean;
}

const JUR_LEVELS = [
  { value: 1, label: 'National' },
  { value: 2, label: 'StateOrProvince' },
  { value: 3, label: 'Municipal' },
];

const TAX_TYPES = [
  { value: 1, label: 'VAT' },
  { value: 2, label: 'GST' },
  { value: 3, label: 'SalesTax' },
  { value: 4, label: 'ServiceTax' },
  { value: 5, label: 'Withholding' },
];

const EXEMPTION_STATUSES = [
  { value: 1, label: 'Taxable' },
  { value: 2, label: 'ZeroRated' },
  { value: 3, label: 'Exempt' },
];

const CALC_BASIS = [
  { value: 1, label: 'NetAmount' },
  { value: 2, label: 'GrossAmount' },
  { value: 3, label: 'PerUnit' },
];

const TAX_ID_TYPES = [
  { value: 1, label: 'PAN' },
  { value: 2, label: 'VAT' },
  { value: 3, label: 'EIN' },
  { value: 4, label: 'TIN' },
  { value: 99, label: 'Other' },
];

function enumToNumber(val: string | number, options: Array<{ value: number; label: string }>): number {
  if (typeof val === 'number') return val;
  const found = options.find((o) => o.label.toLowerCase() === String(val).toLowerCase());
  return found ? found.value : options[0].value;
}

export const TaxMastersPanel: React.FC<TaxMastersPanelProps> = ({
  clientId,
  scopeGeneration,
  initialSection = 'jurisdictions',
  singleSectionMode = false,
}) => {
  const { isStaff, hasAnyPermission } = useAuth();
  const { navigate } = useRouter();
  const { isBusy, run } = useSingleFlight(scopeGeneration, clientId);
  const { capture, isCurrent } = useScopeGuard(scopeGeneration, clientId);

  const canManageTax = isStaff && hasAnyPermission(['global:compliance:manage', 'billing:manage-rates']);
  const canManageClientProfiles = isStaff && hasAnyPermission(['billing:manage-rates', 'clients:edit', 'global:compliance:manage']);
  const canViewLegalEntities = isStaff && hasAnyPermission(['global:legal-entities:view', 'global:legal-entities:manage']);
  const canViewFxRates = isStaff && hasAnyPermission(['global:fx-rates:view', 'global:fx-rates:manage', 'billing:manage-rates']);

  const [section, setSection] = useState<TaxMastersSection>(initialSection);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  const [jurisdictions, setJurisdictions] = useState<TaxJurisdictionDto[]>([]);
  const [rules, setRules] = useState<TaxRateRuleDto[]>([]);
  const [profiles, setProfiles] = useState<ClientTaxProfileDto[]>([]);
  const [legalEntities, setLegalEntities] = useState<LegalEntityDto[]>([]);

  // Jurisdiction modal
  const [jurModalOpen, setJurModalOpen] = useState(false);
  const [editingJur, setEditingJur] = useState<TaxJurisdictionDto | null>(null);
  const [jurForm, setJurForm] = useState({
    jurisdictionCode: '',
    name: '',
    countryCode: 'NP',
    jurisdictionLevel: 1,
    taxAuthorityName: '',
    defaultCurrencyCode: 'NPR',
  });

  // Rule modal
  const [ruleModalOpen, setRuleModalOpen] = useState(false);
  const [editingRule, setEditingRule] = useState<TaxRateRuleDto | null>(null);
  const [ruleForm, setRuleForm] = useState({
    taxJurisdictionId: '',
    legalEntityId: '',
    ruleCode: '',
    ruleName: '',
    taxType: 1,
    exemptionTreatment: 1,
    calculationBasis: 1,
    ratePercentage: '13',
    applicableActivityCategory: '',
    effectiveFromUtc: new Date().toISOString().slice(0, 10),
    effectiveToUtc: '',
    statutoryReference: '',
  });

  // Client Tax Profile modal
  const [profileModalOpen, setProfileModalOpen] = useState(false);
  const [editingProfile, setEditingProfile] = useState<ClientTaxProfileDto | null>(null);
  const [profileForm, setProfileForm] = useState({
    clientId: clientId ?? '',
    taxJurisdictionId: '',
    countryCode: 'NP',
    taxIdentifierType: 1,
    taxRegistrationNumber: '',
    exemptionStatus: 1,
    exemptionCertificateNumber: '',
    exemptionCertificateExpiresAtUtc: '',
    effectiveFromUtc: new Date().toISOString().slice(0, 10),
    effectiveToUtc: '',
    isDefaultForJurisdiction: true,
  });

  // FX Converter state
  const [fxAmount, setFxAmount] = useState('1000');
  const [fxFrom, setFxFrom] = useState('USD');
  const [fxTo, setFxTo] = useState('NPR');
  const [fxDate, setFxDate] = useState(new Date().toISOString().slice(0, 10));
  const [fxResult, setFxResult] = useState<FxConversionResultDto | null>(null);

  // R01: Clear stale scope state & close/clear all editing dialogs on scope changes
  useEffect(() => {
    setProfiles([]);
    setFxResult(null);
    setJurModalOpen(false);
    setEditingJur(null);
    setRuleModalOpen(false);
    setEditingRule(null);
    setProfileModalOpen(false);
    setEditingProfile(null);
    setProfileForm((p) => ({ ...p, clientId: clientId ?? '' }));
    setError(null);
    setSuccess(null);
  }, [scopeGeneration, clientId]);

  const loadData = useCallback(
    async (signal?: AbortSignal) => {
      const snap = capture();
      setLoading(true);
      setError(null);
      try {
        if (isStaff && (section === 'jurisdictions' || section === 'rules' || section === 'profiles')) {
          const jurs = await taxMastersApi.listTaxJurisdictions({}, signal);
          if (!isCurrent(snap)) return;
          setJurisdictions(jurs);
        }
        if (isStaff && section === 'rules') {
          const [rList, leList] = await Promise.all([
            taxMastersApi.listTaxRateRules({}, signal),
            canViewLegalEntities ? taxMastersApi.listLegalEntities({}, signal) : Promise.resolve([]),
          ]);
          if (!isCurrent(snap)) return;
          setRules(rList);
          setLegalEntities(leList);
        }
        if (section === 'profiles' && clientId) {
          const pList = await taxMastersApi.listClientTaxProfiles({ clientId }, signal);
          if (!isCurrent(snap)) return;
          setProfiles(pList);
        } else if (section === 'profiles' && isStaff && !clientId) {
          const pList = await taxMastersApi.listClientTaxProfiles({}, signal);
          if (!isCurrent(snap)) return;
          setProfiles(pList);
        }
      } catch (err) {
        if (isCurrent(snap) && !isAbortError(err)) {
          setError(formatBillingApiError(err));
        }
      } finally {
        if (isCurrent(snap)) {
          setLoading(false);
        }
      }
    },
    [section, clientId, isStaff, canViewLegalEntities, capture, isCurrent],
  );

  useEffect(() => {
    const ac = new AbortController();
    void loadData(ac.signal);
    return () => ac.abort();
  }, [loadData]);

  // --- Handlers: Jurisdictions ---
  const openCreateJur = () => {
    setEditingJur(null);
    setJurForm({
      jurisdictionCode: '',
      name: '',
      countryCode: 'NP',
      jurisdictionLevel: 1,
      taxAuthorityName: '',
      defaultCurrencyCode: 'NPR',
    });
    setJurModalOpen(true);
  };

  const openEditJur = (j: TaxJurisdictionDto) => {
    setEditingJur(j);
    setJurForm({
      jurisdictionCode: j.jurisdictionCode,
      name: j.name,
      countryCode: j.countryCode,
      jurisdictionLevel: enumToNumber(j.jurisdictionLevel, JUR_LEVELS),
      taxAuthorityName: j.taxAuthorityName ?? '',
      defaultCurrencyCode: j.defaultCurrencyCode,
    });
    setJurModalOpen(true);
  };

  const submitJur = (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setSuccess(null);
    void run(
      async () => {
        const payload = {
          jurisdictionCode: jurForm.jurisdictionCode.trim(),
          name: jurForm.name.trim(),
          countryCode: jurForm.countryCode.trim().toUpperCase(),
          jurisdictionLevel: Number(jurForm.jurisdictionLevel),
          taxAuthorityName: jurForm.taxAuthorityName.trim() || null,
          defaultCurrencyCode: jurForm.defaultCurrencyCode.trim().toUpperCase(),
        };
        if (editingJur) {
          return taxMastersApi.updateTaxJurisdiction(editingJur.id, {
            ...payload,
            expectedConfigRevision: editingJur.configRevision,
          });
        }
        return taxMastersApi.createTaxJurisdiction(payload);
      },
      () => {
        setJurModalOpen(false);
        setSuccess(editingJur ? 'Tax jurisdiction updated.' : 'Tax jurisdiction created.');
        void loadData();
      },
      (err) => setError(formatBillingApiError(err)),
    );
  };

  // --- Handlers: Rules ---
  const openCreateRule = () => {
    setEditingRule(null);
    setRuleForm({
      taxJurisdictionId: jurisdictions[0]?.id ?? '',
      legalEntityId: '',
      ruleCode: '',
      ruleName: '',
      taxType: 1,
      exemptionTreatment: 1,
      calculationBasis: 1,
      ratePercentage: '13',
      applicableActivityCategory: '',
      effectiveFromUtc: new Date().toISOString().slice(0, 10),
      effectiveToUtc: '',
      statutoryReference: '',
    });
    setRuleModalOpen(true);
  };

  const openEditRule = (r: TaxRateRuleDto) => {
    setEditingRule(r);
    setRuleForm({
      taxJurisdictionId: r.taxJurisdictionId,
      legalEntityId: r.legalEntityId ?? '',
      ruleCode: r.ruleCode,
      ruleName: r.ruleName,
      taxType: enumToNumber(r.taxType, TAX_TYPES),
      exemptionTreatment: enumToNumber(r.exemptionTreatment, EXEMPTION_STATUSES),
      calculationBasis: enumToNumber(r.calculationBasis, CALC_BASIS),
      ratePercentage: String(r.ratePercentage),
      applicableActivityCategory: r.applicableActivityCategory ?? '',
      effectiveFromUtc: r.effectiveFromUtc.slice(0, 10),
      effectiveToUtc: r.effectiveToUtc ? r.effectiveToUtc.slice(0, 10) : '',
      statutoryReference: r.statutoryReference ?? '',
    });
    setRuleModalOpen(true);
  };

  const submitRule = (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setSuccess(null);
    void run(
      async () => {
        const payload = {
          taxJurisdictionId: ruleForm.taxJurisdictionId,
          legalEntityId: ruleForm.legalEntityId || null,
          ruleCode: ruleForm.ruleCode.trim(),
          ruleName: ruleForm.ruleName.trim(),
          taxType: Number(ruleForm.taxType),
          exemptionTreatment: Number(ruleForm.exemptionTreatment),
          calculationBasis: Number(ruleForm.calculationBasis),
          ratePercentage: Number(ruleForm.ratePercentage),
          applicableActivityCategory: ruleForm.applicableActivityCategory.trim() || null,
          effectiveFromUtc: `${ruleForm.effectiveFromUtc}T00:00:00Z`,
          effectiveToUtc: ruleForm.effectiveToUtc ? `${ruleForm.effectiveToUtc}T23:59:59Z` : null,
          statutoryReference: ruleForm.statutoryReference.trim() || null,
        };
        if (editingRule) {
          return taxMastersApi.updateTaxRateRule(editingRule.id, {
            ...payload,
            expectedConfigRevision: editingRule.configRevision,
          });
        }
        return taxMastersApi.createTaxRateRule(payload);
      },
      () => {
        setRuleModalOpen(false);
        setSuccess(editingRule ? 'Tax rate rule updated.' : 'Tax rate rule created.');
        void loadData();
      },
      (err) => setError(formatBillingApiError(err)),
    );
  };

  // --- Handlers: Client Tax Profiles ---
  const openCreateProfile = () => {
    setEditingProfile(null);
    setProfileForm({
      clientId: clientId ?? '',
      taxJurisdictionId: jurisdictions[0]?.id ?? '',
      countryCode: jurisdictions[0]?.countryCode ?? 'NP',
      taxIdentifierType: 1,
      taxRegistrationNumber: '',
      exemptionStatus: 1,
      exemptionCertificateNumber: '',
      exemptionCertificateExpiresAtUtc: '',
      effectiveFromUtc: new Date().toISOString().slice(0, 10),
      effectiveToUtc: '',
      isDefaultForJurisdiction: true,
    });
    setProfileModalOpen(true);
  };

  const openEditProfile = (p: ClientTaxProfileDto) => {
    setEditingProfile(p);
    setProfileForm({
      clientId: p.clientId,
      taxJurisdictionId: p.taxJurisdictionId,
      countryCode: p.countryCode,
      taxIdentifierType: enumToNumber(p.taxIdentifierType, TAX_ID_TYPES),
      taxRegistrationNumber: p.taxRegistrationNumber ?? '',
      exemptionStatus: enumToNumber(p.exemptionStatus, EXEMPTION_STATUSES),
      exemptionCertificateNumber: p.exemptionCertificateNumber ?? '',
      exemptionCertificateExpiresAtUtc: p.exemptionCertificateExpiresAtUtc ? p.exemptionCertificateExpiresAtUtc.slice(0, 10) : '',
      effectiveFromUtc: p.effectiveFromUtc.slice(0, 10),
      effectiveToUtc: p.effectiveToUtc ? p.effectiveToUtc.slice(0, 10) : '',
      isDefaultForJurisdiction: p.isDefaultForJurisdiction,
    });
    setProfileModalOpen(true);
  };

  const submitProfile = (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setSuccess(null);
    void run(
      async () => {
        if (editingProfile) {
          return taxMastersApi.updateClientTaxProfile(editingProfile.id, {
            taxJurisdictionId: profileForm.taxJurisdictionId,
            countryCode: profileForm.countryCode.trim().toUpperCase(),
            taxIdentifierType: Number(profileForm.taxIdentifierType),
            taxRegistrationNumber: profileForm.taxRegistrationNumber.trim() || null,
            exemptionStatus: Number(profileForm.exemptionStatus),
            exemptionCertificateNumber: profileForm.exemptionCertificateNumber.trim() || null,
            exemptionCertificateExpiresAtUtc: profileForm.exemptionCertificateExpiresAtUtc
              ? `${profileForm.exemptionCertificateExpiresAtUtc}T23:59:59Z`
              : null,
            effectiveFromUtc: `${profileForm.effectiveFromUtc}T00:00:00Z`,
            effectiveToUtc: profileForm.effectiveToUtc ? `${profileForm.effectiveToUtc}T23:59:59Z` : null,
            isDefaultForJurisdiction: profileForm.isDefaultForJurisdiction,
            expectedConfigRevision: editingProfile.configRevision,
          });
        }
        return taxMastersApi.createClientTaxProfile({
          clientId: profileForm.clientId,
          taxJurisdictionId: profileForm.taxJurisdictionId,
          countryCode: profileForm.countryCode.trim().toUpperCase(),
          taxIdentifierType: Number(profileForm.taxIdentifierType),
          taxRegistrationNumber: profileForm.taxRegistrationNumber.trim() || null,
          exemptionStatus: Number(profileForm.exemptionStatus),
          exemptionCertificateNumber: profileForm.exemptionCertificateNumber.trim() || null,
          exemptionCertificateExpiresAtUtc: profileForm.exemptionCertificateExpiresAtUtc
            ? `${profileForm.exemptionCertificateExpiresAtUtc}T23:59:59Z`
            : null,
          effectiveFromUtc: `${profileForm.effectiveFromUtc}T00:00:00Z`,
          effectiveToUtc: profileForm.effectiveToUtc ? `${profileForm.effectiveToUtc}T23:59:59Z` : null,
          isDefaultForJurisdiction: profileForm.isDefaultForJurisdiction,
        });
      },
      () => {
        setProfileModalOpen(false);
        setSuccess(editingProfile ? 'Client tax profile updated.' : 'Client tax profile created.');
        void loadData();
      },
      (err) => setError(formatBillingApiError(err)),
    );
  };

  const handleFxConvert = (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    void run(
      () =>
        taxMastersApi.convertFx({
          amount: Number(fxAmount),
          fromCurrencyCode: fxFrom.trim().toUpperCase(),
          toCurrencyCode: fxTo.trim().toUpperCase(),
          effectiveDateUtc: `${fxDate}T00:00:00Z`,
        }),
      (res) => setFxResult(res),
      (err) => setError(formatBillingApiError(err)),
    );
  };

  return (
    <div className="billing-panel">
      {!singleSectionMode && (
        <div className="billing-card">
          <div className="billing-card-header">
            <div>
              <h2 className="billing-card-title">Financial &amp; Tax Master Administration</h2>
              <p className="billing-card-subtitle">
                Manage tax jurisdictions, rate rules, client tax profiles, and launch existing Legal Entity / FX Rate admin workspaces.
              </p>
            </div>
            <div className="billing-actions-row">
              {canViewLegalEntities && (
                <button
                  type="button"
                  className="btn btn-outline billing-btn-sm"
                  onClick={() => navigate('/app/admin/legal-entities')}
                >
                  Open Legal Entities Admin
                </button>
              )}
              {canViewFxRates && (
                <button
                  type="button"
                  className="btn btn-outline billing-btn-sm"
                  onClick={() => navigate('/app/admin/fx-rates')}
                >
                  Open FX Rate Bulletins
                </button>
              )}
            </div>
          </div>
          <div className="billing-subtabs" role="tablist" aria-label="Tax master sections">
            {isStaff && (
              <>
                <button
                  type="button"
                  role="tab"
                  aria-selected={section === 'jurisdictions'}
                  className={`billing-subtab-btn ${section === 'jurisdictions' ? 'active' : ''}`}
                  onClick={() => setSection('jurisdictions')}
                >
                  Tax Jurisdictions
                </button>
                <button
                  type="button"
                  role="tab"
                  aria-selected={section === 'rules'}
                  className={`billing-subtab-btn ${section === 'rules' ? 'active' : ''}`}
                  onClick={() => setSection('rules')}
                >
                  Tax Rate Rules
                </button>
              </>
            )}
            <button
              type="button"
              role="tab"
              aria-selected={section === 'profiles'}
              className={`billing-subtab-btn ${section === 'profiles' ? 'active' : ''}`}
              onClick={() => setSection('profiles')}
            >
              Client Tax Profiles
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={section === 'fx-converter'}
              className={`billing-subtab-btn ${section === 'fx-converter' ? 'active' : ''}`}
              onClick={() => setSection('fx-converter')}
            >
              FX Conversion Lookup
            </button>
          </div>
        </div>
      )}

      <BillingAlert tone="error" message={error} onDismiss={() => setError(null)} />
      <BillingAlert tone="success" message={success} onDismiss={() => setSuccess(null)} />

      {/* 1. Tax Jurisdictions */}
      {section === 'jurisdictions' && isStaff && (
        <div className="billing-card">
          <div className="billing-card-header">
            <h3 className="billing-card-title">Tax Jurisdictions</h3>
            <div className="billing-actions-row">
              <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadData()} disabled={loading}>
                Refresh
              </button>
              {canManageTax && (
                <button type="button" className="btn btn-primary billing-btn-sm" onClick={openCreateJur}>
                  New Jurisdiction
                </button>
              )}
            </div>
          </div>
          {jurisdictions.length === 0 ? (
            <div className="billing-empty">{loading ? 'Loading tax jurisdictions...' : 'No tax jurisdictions found.'}</div>
          ) : (
            <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Tax jurisdictions table">
              <table className="billing-table">
                <thead>
                  <tr>
                    <th>Code</th>
                    <th>Name</th>
                    <th>Country</th>
                    <th>Level</th>
                    <th>Authority</th>
                    <th>Currency</th>
                    <th>Rev</th>
                    <th>Status</th>
                    {canManageTax && <th>Actions</th>}
                  </tr>
                </thead>
                <tbody>
                  {jurisdictions.map((j) => (
                    <tr key={j.id}>
                      <td><code>{j.jurisdictionCode}</code></td>
                      <td>{j.name}</td>
                      <td>{j.countryCode}</td>
                      <td>{String(j.jurisdictionLevel)}</td>
                      <td>{j.taxAuthorityName ?? '—'}</td>
                      <td>{j.defaultCurrencyCode}</td>
                      <td className="billing-num">v{j.configRevision}</td>
                      <td><BillingStatusBadge status={j.isActive ? 'Active' : 'Archived'} /></td>
                      {canManageTax && (
                        <td>
                          <div className="billing-actions-row">
                            <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => openEditJur(j)}>
                              Edit
                            </button>
                            <button
                              type="button"
                              className="btn btn-outline billing-btn-sm"
                              disabled={isBusy}
                              onClick={() =>
                                void run(
                                  () => taxMastersApi.setTaxJurisdictionStatus(j.id, !j.isActive),
                                  () => {
                                    setSuccess(`Jurisdiction ${j.jurisdictionCode} ${j.isActive ? 'deactivated' : 'activated'}.`);
                                    void loadData();
                                  },
                                  (err) => setError(formatBillingApiError(err)),
                                )
                              }
                            >
                              {j.isActive ? 'Deactivate' : 'Activate'}
                            </button>
                          </div>
                        </td>
                      )}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {/* 2. Tax Rate Rules */}
      {section === 'rules' && isStaff && (
        <div className="billing-card">
          <div className="billing-card-header">
            <h3 className="billing-card-title">Tax Rate Rules</h3>
            <div className="billing-actions-row">
              <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadData()} disabled={loading}>
                Refresh
              </button>
              {canManageTax && (
                <button type="button" className="btn btn-primary billing-btn-sm" onClick={openCreateRule} disabled={jurisdictions.length === 0}>
                  New Tax Rule
                </button>
              )}
            </div>
          </div>
          {rules.length === 0 ? (
            <div className="billing-empty">{loading ? 'Loading tax rate rules...' : 'No tax rate rules found.'}</div>
          ) : (
            <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Tax rate rules table">
              <table className="billing-table">
                <thead>
                  <tr>
                    <th>Rule Code</th>
                    <th>Name</th>
                    <th>Type</th>
                    <th>Treatment</th>
                    <th>Rate %</th>
                    <th>Effective Window</th>
                    <th>Rev</th>
                    <th>Status</th>
                    {canManageTax && <th>Actions</th>}
                  </tr>
                </thead>
                <tbody>
                  {rules.map((r) => (
                    <tr key={r.id}>
                      <td><code>{r.ruleCode}</code></td>
                      <td>{r.ruleName}</td>
                      <td>{String(r.taxType)}</td>
                      <td>{String(r.exemptionTreatment)}</td>
                      <td className="billing-num">{r.ratePercentage}%</td>
                      <td>{formatUtcDate(r.effectiveFromUtc)} &rarr; {r.effectiveToUtc ? formatUtcDate(r.effectiveToUtc) : 'Open'}</td>
                      <td className="billing-num">v{r.configRevision}</td>
                      <td><BillingStatusBadge status={r.isActive ? 'Active' : 'Archived'} /></td>
                      {canManageTax && (
                        <td>
                          <div className="billing-actions-row">
                            <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => openEditRule(r)}>
                              Edit
                            </button>
                            <button
                              type="button"
                              className="btn btn-outline billing-btn-sm"
                              disabled={isBusy}
                              onClick={() =>
                                void run(
                                  () => taxMastersApi.setTaxRateRuleStatus(r.id, !r.isActive),
                                  () => {
                                    setSuccess(`Rule ${r.ruleCode} ${r.isActive ? 'deactivated' : 'activated'}.`);
                                    void loadData();
                                  },
                                  (err) => setError(formatBillingApiError(err)),
                                )
                              }
                            >
                              {r.isActive ? 'Deactivate' : 'Activate'}
                            </button>
                          </div>
                        </td>
                      )}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {/* 3. Client Tax Profiles */}
      {section === 'profiles' && (
        <div className="billing-card">
          <div className="billing-card-header">
            <h3 className="billing-card-title">Client Tax Profiles</h3>
            <div className="billing-actions-row">
              <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadData()} disabled={loading}>
                Refresh
              </button>
              {canManageClientProfiles && clientId && (
                <button type="button" className="btn btn-primary billing-btn-sm" onClick={openCreateProfile}>
                  New Client Tax Profile
                </button>
              )}
            </div>
          </div>
          {profiles.length === 0 ? (
            <div className="billing-empty">{loading ? 'Loading client tax profiles...' : 'No client tax profiles found for current scope.'}</div>
          ) : (
            <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Client tax profiles table">
              <table className="billing-table">
                <thead>
                  <tr>
                    <th>Country</th>
                    <th>Tax ID Type</th>
                    <th>Tax Reg #</th>
                    <th>Exemption</th>
                    <th>Effective Window</th>
                    <th>Default</th>
                    <th>Status</th>
                    {canManageClientProfiles && <th>Actions</th>}
                  </tr>
                </thead>
                <tbody>
                  {profiles.map((p) => (
                    <tr key={p.id}>
                      <td>{p.countryCode}</td>
                      <td>{String(p.taxIdentifierType)}</td>
                      <td><code>{p.taxRegistrationNumber ?? '—'}</code></td>
                      <td>{String(p.exemptionStatus)}</td>
                      <td>{formatUtcDate(p.effectiveFromUtc)} &rarr; {p.effectiveToUtc ? formatUtcDate(p.effectiveToUtc) : 'Open'}</td>
                      <td>{p.isDefaultForJurisdiction ? 'Yes' : 'No'}</td>
                      <td><BillingStatusBadge status={p.isActive ? 'Active' : 'Archived'} /></td>
                      {canManageClientProfiles && (
                        <td>
                          <div className="billing-actions-row">
                            <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => openEditProfile(p)}>
                              Edit
                            </button>
                            <button
                              type="button"
                              className="btn btn-outline billing-btn-sm"
                              disabled={isBusy}
                              onClick={() =>
                                void run(
                                  () => taxMastersApi.setClientTaxProfileStatus(p.id, !p.isActive),
                                  () => {
                                    setSuccess('Client tax profile status updated.');
                                    void loadData();
                                  },
                                  (err) => setError(formatBillingApiError(err)),
                                )
                              }
                            >
                              {p.isActive ? 'Deactivate' : 'Activate'}
                            </button>
                          </div>
                        </td>
                      )}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {/* 4. FX Conversion Lookup */}
      {section === 'fx-converter' && (
        <div className="billing-card">
          <div className="billing-card-header">
            <div>
              <h3 className="billing-card-title">Authoritative FX Conversion Lookup</h3>
              <p className="billing-card-subtitle">Executes server-side FX rate resolution from approved FX rate bulletins.</p>
            </div>
          </div>
          <form onSubmit={handleFxConvert} className="billing-grid-3" style={{ alignItems: 'end' }}>
            <div className="form-field-group">
              <label className="field-label" htmlFor="fx-amount">Amount</label>
              <input id="fx-amount" type="number" step="0.0001" className="form-input" value={fxAmount} onChange={(e) => setFxAmount(e.target.value)} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="fx-from">From Currency (ISO-3)</label>
              <input id="fx-from" className="form-input" maxLength={3} value={fxFrom} onChange={(e) => setFxFrom(e.target.value.toUpperCase())} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="fx-to">To Currency (ISO-3)</label>
              <input id="fx-to" className="form-input" maxLength={3} value={fxTo} onChange={(e) => setFxTo(e.target.value.toUpperCase())} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="fx-date">Effective Date (UTC)</label>
              <input id="fx-date" type="date" className="form-input" value={fxDate} onChange={(e) => setFxDate(e.target.value)} required />
            </div>
            <div>
              <button type="submit" className="btn btn-primary" disabled={isBusy}>
                {isBusy ? 'Converting...' : 'Convert via Backend'}
              </button>
            </div>
          </form>
          {fxResult && (
            <div className="billing-kpi-row" style={{ marginTop: 14 }}>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Converted Amount</div>
                <div className="billing-kpi-value">{formatNullableMoney(fxResult.convertedAmount, fxResult.toCurrencyCode)}</div>
              </div>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Effective Unit Rate</div>
                <div className="billing-kpi-value">{fxResult.effectiveUnitRate}</div>
              </div>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Authority &amp; Bulletin</div>
                <div className="billing-kpi-value" style={{ fontSize: '0.95rem' }}>{fxResult.sourceAuthority} / {fxResult.bulletinVersion}</div>
              </div>
            </div>
          )}
        </div>
      )}

      {/* Modals */}
      <Modal isOpen={jurModalOpen} onClose={() => setJurModalOpen(false)} title={editingJur ? 'Edit Tax Jurisdiction' : 'New Tax Jurisdiction'}>
        <form onSubmit={submitJur} className="outbound-form-stack">
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="jur-code">Jurisdiction Code *</label>
              <input id="jur-code" className="form-input" value={jurForm.jurisdictionCode} onChange={(e) => setJurForm({ ...jurForm, jurisdictionCode: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="jur-name">Name *</label>
              <input id="jur-name" className="form-input" value={jurForm.name} onChange={(e) => setJurForm({ ...jurForm, name: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="jur-country">Country Code (ISO-2) *</label>
              <input id="jur-country" className="form-input" maxLength={2} value={jurForm.countryCode} onChange={(e) => setJurForm({ ...jurForm, countryCode: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="jur-curr">Default Currency *</label>
              <input id="jur-curr" className="form-input" maxLength={3} value={jurForm.defaultCurrencyCode} onChange={(e) => setJurForm({ ...jurForm, defaultCurrencyCode: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="jur-level">Level</label>
              <select id="jur-level" className="form-select" value={jurForm.jurisdictionLevel} onChange={(e) => setJurForm({ ...jurForm, jurisdictionLevel: Number(e.target.value) })}>
                {JUR_LEVELS.map((l) => <option key={l.value} value={l.value}>{l.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="jur-auth">Tax Authority</label>
              <input id="jur-auth" className="form-input" value={jurForm.taxAuthorityName} onChange={(e) => setJurForm({ ...jurForm, taxAuthorityName: e.target.value })} />
            </div>
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setJurModalOpen(false)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>{isBusy ? 'Saving...' : 'Save'}</button>
          </div>
        </form>
      </Modal>

      <Modal isOpen={ruleModalOpen} onClose={() => setRuleModalOpen(false)} title={editingRule ? 'Edit Tax Rate Rule' : 'New Tax Rate Rule'}>
        <form onSubmit={submitRule} className="outbound-form-stack">
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-jur">Tax Jurisdiction *</label>
              <select id="rule-jur" className="form-select" value={ruleForm.taxJurisdictionId} onChange={(e) => setRuleForm({ ...ruleForm, taxJurisdictionId: e.target.value })} required>
                {jurisdictions.map((j) => <option key={j.id} value={j.id}>{j.jurisdictionCode} — {j.name}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-le">Legal Entity (Optional)</label>
              <select id="rule-le" className="form-select" value={ruleForm.legalEntityId} onChange={(e) => setRuleForm({ ...ruleForm, legalEntityId: e.target.value })}>
                <option value="">All Legal Entities in Jurisdiction</option>
                {legalEntities.map((le) => <option key={le.id} value={le.id}>{le.legalCode} — {le.legalName}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-code">Rule Code *</label>
              <input id="rule-code" className="form-input" value={ruleForm.ruleCode} onChange={(e) => setRuleForm({ ...ruleForm, ruleCode: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-name">Rule Name *</label>
              <input id="rule-name" className="form-input" value={ruleForm.ruleName} onChange={(e) => setRuleForm({ ...ruleForm, ruleName: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-type">Tax Type</label>
              <select id="rule-type" className="form-select" value={ruleForm.taxType} onChange={(e) => setRuleForm({ ...ruleForm, taxType: Number(e.target.value) })}>
                {TAX_TYPES.map((t) => <option key={t.value} value={t.value}>{t.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-ex">Exemption Treatment</label>
              <select id="rule-ex" className="form-select" value={ruleForm.exemptionTreatment} onChange={(e) => setRuleForm({ ...ruleForm, exemptionTreatment: Number(e.target.value) })}>
                {EXEMPTION_STATUSES.map((t) => <option key={t.value} value={t.value}>{t.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-rate">Rate Percentage (0–100) *</label>
              <input id="rule-rate" type="number" step="0.0001" className="form-input" value={ruleForm.ratePercentage} onChange={(e) => setRuleForm({ ...ruleForm, ratePercentage: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-from">Effective From (UTC) *</label>
              <input id="rule-from" type="date" className="form-input" value={ruleForm.effectiveFromUtc} onChange={(e) => setRuleForm({ ...ruleForm, effectiveFromUtc: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-to">Effective To (UTC)</label>
              <input id="rule-to" type="date" className="form-input" value={ruleForm.effectiveToUtc} onChange={(e) => setRuleForm({ ...ruleForm, effectiveToUtc: e.target.value })} />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="rule-ref">Statutory Reference</label>
              <input id="rule-ref" className="form-input" value={ruleForm.statutoryReference} onChange={(e) => setRuleForm({ ...ruleForm, statutoryReference: e.target.value })} />
            </div>
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setRuleModalOpen(false)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>{isBusy ? 'Saving...' : 'Save'}</button>
          </div>
        </form>
      </Modal>

      <Modal isOpen={profileModalOpen} onClose={() => setProfileModalOpen(false)} title={editingProfile ? 'Edit Client Tax Profile' : 'New Client Tax Profile'}>
        <form onSubmit={submitProfile} className="outbound-form-stack">
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="prof-jur">Tax Jurisdiction *</label>
              <select id="prof-jur" className="form-select" value={profileForm.taxJurisdictionId} onChange={(e) => setProfileForm({ ...profileForm, taxJurisdictionId: e.target.value })} required>
                {jurisdictions.map((j) => <option key={j.id} value={j.id}>{j.jurisdictionCode} — {j.name}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="prof-country">Country Code (ISO-2) *</label>
              <input id="prof-country" className="form-input" maxLength={2} value={profileForm.countryCode} onChange={(e) => setProfileForm({ ...profileForm, countryCode: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="prof-idtype">Tax Identifier Type</label>
              <select id="prof-idtype" className="form-select" value={profileForm.taxIdentifierType} onChange={(e) => setProfileForm({ ...profileForm, taxIdentifierType: Number(e.target.value) })}>
                {TAX_ID_TYPES.map((t) => <option key={t.value} value={t.value}>{t.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="prof-reg">Tax Registration #</label>
              <input id="prof-reg" className="form-input" value={profileForm.taxRegistrationNumber} onChange={(e) => setProfileForm({ ...profileForm, taxRegistrationNumber: e.target.value })} />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="prof-ex">Exemption Status</label>
              <select id="prof-ex" className="form-select" value={profileForm.exemptionStatus} onChange={(e) => setProfileForm({ ...profileForm, exemptionStatus: Number(e.target.value) })}>
                {EXEMPTION_STATUSES.map((t) => <option key={t.value} value={t.value}>{t.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="prof-from">Effective From (UTC) *</label>
              <input id="prof-from" type="date" className="form-input" value={profileForm.effectiveFromUtc} onChange={(e) => setProfileForm({ ...profileForm, effectiveFromUtc: e.target.value })} required />
            </div>
          </div>
          <label className="checkbox-label">
            <input type="checkbox" className="form-checkbox" checked={profileForm.isDefaultForJurisdiction} onChange={(e) => setProfileForm({ ...profileForm, isDefaultForJurisdiction: e.target.checked })} />
            Default profile for jurisdiction
          </label>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setProfileModalOpen(false)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>{isBusy ? 'Saving...' : 'Save'}</button>
          </div>
        </form>
      </Modal>
    </div>
  );
};
