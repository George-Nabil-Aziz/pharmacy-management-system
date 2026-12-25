/**
 * Addresses and the database of the end-to-end tests, apart from those of development. The variables allow two runs on one
 * computer: PHARMACY_PG_PORT (server of tools/db-local), PHARMACY_E2E_DATABASE, PHARMACY_E2E_API_PORT, PHARMACY_E2E_WEB_PORT.
 */
const { PHARMACY_PG_PORT, PHARMACY_E2E_DATABASE, PHARMACY_E2E_API_PORT, PHARMACY_E2E_WEB_PORT } = process.env;
export const API_URL = `http://localhost:${PHARMACY_E2E_API_PORT ?? 5091}`;
export const WEB_URL = `http://localhost:${PHARMACY_E2E_WEB_PORT ?? 5191}`;

const server = { host: '127.0.0.1', port: Number(PHARMACY_PG_PORT ?? 5434), user: 'pms_owner', password: 'pms_dev_password' }; // the local server of tools/db-local
/** Deleted and created again by every run. */
export const DATABASE = PHARMACY_E2E_DATABASE ?? 'pharmacy_e2e';
if (!/^\w*e2e\w*$/.test(DATABASE)) throw new Error('The name of the test database must contain "e2e", because every run deletes it.');
export const postgres = (database: string) => ({ ...server, database });
export const CONNECTION_STRING = `Host=${server.host};Port=${server.port};Username=${server.user};Password=${server.password};Database=${DATABASE}`;

export const PASSWORD = 'Nile-Pharma-2026';
export const OWNER = { email: 'owner@example.eg', temporaryPassword: 'Change-Me-2026' };
