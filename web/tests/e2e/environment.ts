/** Addresses and the database of the end-to-end tests, apart from those of development. */
export const API_URL = 'http://localhost:5091';
export const WEB_URL = 'http://localhost:5191';

const server = { host: '127.0.0.1', port: 5434, user: 'pms_owner', password: 'pms_dev_password' }; // the local server of tools/db-local
export const DATABASE = 'pharmacy_e2e';
export const postgres = (database: string) => ({ ...server, database });
export const CONNECTION_STRING = `Host=${server.host};Port=${server.port};Username=${server.user};Password=${server.password};Database=${DATABASE}`;

export const PASSWORD = 'Nile-Pharma-2026';
export const OWNER = { email: 'owner@example.eg', temporaryPassword: 'Change-Me-2026' };
