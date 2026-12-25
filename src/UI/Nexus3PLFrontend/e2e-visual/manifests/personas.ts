export type PersonaId =
  | 'public'
  | 'superadmin'
  | 'clientadmin'
  | 'admin-staff'
  | 'restricted-staff'
  | 'client-user'
  | 'driver';

export type PersonaAvailability = 'verified-seeded' | 'unprovisioned' | 'unsupported';

export interface PersonaDefinition {
  id: PersonaId;
  label: string;
  availability: PersonaAvailability;
  emailEnvVar?: string;
  passwordEnvVar?: string;
  defaultDevEmail?: string;
  notes: string;
}

/**
 * Typed persona registry for Phase 7.7.2 Visual QA.
 * SECURITY: Never embed real or privileged passwords in source code.
 * Supply credentials at runtime via environment variables (QA_SUPERADMIN_PASSWORD, QA_CLIENTADMIN_PASSWORD).
 */
export const PERSONA_REGISTRY: ReadonlyArray<PersonaDefinition> = [
  {
    id: 'public',
    label: 'Public Unauthenticated Visitor',
    availability: 'verified-seeded',
    notes: 'Accesses /, /login, and /track/:token without session tokens.',
  },
  {
    id: 'superadmin',
    label: 'SuperAdmin (Platform Staff)',
    availability: 'verified-seeded',
    emailEnvVar: 'QA_SUPERADMIN_EMAIL',
    passwordEnvVar: 'QA_SUPERADMIN_PASSWORD',
    defaultDevEmail: 'admin@3pllogistics.com',
    notes: 'Verified seeded account in DbInitializer.cs (Staff / SuperAdmin, Active).',
  },
  {
    id: 'clientadmin',
    label: 'Client Administrator (Apex Tenant)',
    availability: 'verified-seeded',
    emailEnvVar: 'QA_CLIENTADMIN_EMAIL',
    passwordEnvVar: 'QA_CLIENTADMIN_PASSWORD',
    defaultDevEmail: 'client.admin@apexretail.com',
    notes: 'Verified seeded account in DbInitializer.cs (Client / ClientAdmin, active FAC-ORD1 access).',
  },
  {
    id: 'admin-staff',
    label: 'Administrative Staff (Non-SuperAdmin)',
    availability: 'unprovisioned',
    emailEnvVar: 'QA_ADMIN_STAFF_EMAIL',
    passwordEnvVar: 'QA_ADMIN_STAFF_PASSWORD',
    notes: 'Not seeded by default in DbInitializer.cs; supply isolated fixture env vars to test.',
  },
  {
    id: 'restricted-staff',
    label: 'Restricted Staff (No Financial/Workforce Cost)',
    availability: 'unprovisioned',
    emailEnvVar: 'QA_RESTRICTED_STAFF_EMAIL',
    passwordEnvVar: 'QA_RESTRICTED_STAFF_PASSWORD',
    notes: 'Not seeded by default in DbInitializer.cs; supply isolated fixture env vars to test redaction.',
  },
  {
    id: 'client-user',
    label: 'Standard Client User',
    availability: 'unprovisioned',
    emailEnvVar: 'QA_CLIENT_USER_EMAIL',
    passwordEnvVar: 'QA_CLIENT_USER_PASSWORD',
    notes: 'Not seeded by default in DbInitializer.cs; supply isolated fixture env vars to test.',
  },
  {
    id: 'driver',
    label: 'Driver (Mobile Delivery)',
    availability: 'unprovisioned',
    emailEnvVar: 'QA_DRIVER_EMAIL',
    passwordEnvVar: 'QA_DRIVER_PASSWORD',
    notes: 'Not seeded by default in DbInitializer.cs; Driver is explicitly denied analytics/admin APIs (403).',
  },
];
