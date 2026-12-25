/** Addresses and the database of the end-to-end tests, apart from those of development. The variables let two runs share a computer. */
export const API_URL = `http://localhost:${process.env.PHARMACY_E2E_API_PORT ?? 5091}`;
export const WEB_URL = `http://localhost:${process.env.PHARMACY_E2E_WEB_PORT ?? 5191}`;

const server = { host: '127.0.0.1', port: 5434, user: 'pms_owner', password: 'pms_dev_password' }; // the local server of tools/db-local
export const DATABASE = process.env.PHARMACY_E2E_DATABASE ?? 'pharmacy_e2e';
if (!/^pharmacy_e2e\w*$/.test(DATABASE)) throw new Error(`Every run drops its database, so the name must start with pharmacy_e2e: ${DATABASE}`);
export const postgres = (database: string) => ({ ...server, database });
export const CONNECTION_STRING = `Host=${server.host};Port=${server.port};Username=${server.user};Password=${server.password};Database=${DATABASE}`;

export const PASSWORD = 'Nile-Pharma-2026';
export const OWNER = { email: 'owner@example.eg', temporaryPassword: 'Change-Me-2026' };
