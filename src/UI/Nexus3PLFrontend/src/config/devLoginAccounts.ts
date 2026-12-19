export interface DevLoginAccountShortcut {
  id: 'superadmin' | 'clientadmin';
  label: string;
  email: string;
  role: string;
  userType: 'Staff' | 'Client';
}

/**
 * Authoritative list of backend-seeded development account shortcuts.
 * Emails mirror Warehouse3PL.Infrastructure.Persistence.Seed.DbInitializer.SeedUsersAsync.
 *
 * SECURITY: Never store passwords in frontend source code or production bundles.
 * Obtain local development passwords from backend DbInitializer.cs (Development only).
 */
export const DEV_LOGIN_ACCOUNTS: ReadonlyArray<DevLoginAccountShortcut> = [
  {
    id: 'superadmin',
    label: 'SuperAdmin (Platform)',
    email: 'admin@3pllogistics.com',
    role: 'SuperAdmin',
    userType: 'Staff',
  },
  {
    id: 'clientadmin',
    label: 'Client Admin (Apex Tenant)',
    email: 'client.admin@apexretail.com',
    role: 'ClientAdmin',
    userType: 'Client',
  },
];

/**
 * Dev-only login shortcuts must NEVER be enabled in production or demo bundles.
 */
export function isDevQuickFillEnabled(): boolean {
  return Boolean(import.meta.env.DEV);
}
