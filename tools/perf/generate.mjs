// Creates a database with the MVP data profile: one pharmacy with one branch and one year of work, invented data only.
//   node generate.mjs [--db perf_mvp] [--medicines 10000] [--sales 110000] [--patients 20000] [--build]
// The same options on the same day give the same stock, sales and amounts (some ids are random). The result is checked by verify.mjs, which runs at the end.
import fs from 'node:fs';
import path from 'node:path';
import { args, BRANCH_CODE, buildHost, config, connect, email, LOAD_USERS, out, PASSWORD, recreateDatabase, runHost, scalar, scope } from './lib.mjs';
import { verify } from './verify.mjs';

const size = {
  medicines: Number(args.medicines ?? 10_000), // the least popular 20 have 50 more batches each, for the FEFO target
  sales: Number(args.sales ?? 110_000), // about 300 a day
  peakSales: 1_000, // in one cash session, for the Z-report target
  patients: Number(args.patients ?? 20_000),
  suppliers: 50,
  ingredients: 60,
  openPrescriptions: 3_000, // not dispensed; one sale in 14 adds a dispensed one
  notifications: 10_000, // all for the manager
};

if (args.build) buildHost();
const started = Date.now();
await recreateDatabase(config.database);
const definition = path.join(out, 'provision.json');
fs.writeFileSync(definition, JSON.stringify({
  organization: { name: 'صيدلية القياس', legalName: 'Measurement Pharmacy' },
  branch: { code: BRANCH_CODE, name: 'فرع القياس', timeZone: 'Africa/Cairo' },
  owner: { email: email('owner'), fullName: 'Perf Owner', temporaryPassword: PASSWORD },
}));
runHost(config.database, 'provision', definition);

const db = await connect();
const { org, branch, today } = await scope(db);
const owner = await scalar(db, 'SELECT id FROM identity.users');
// The constants of every statement. They are ids and dates of this database, not input.
const [O, B, U, TODAY, BASE] = [`'${org}'::uuid`, `'${branch}'::uuid`, `'${owner}'::uuid`, `date '${today}'`, `timestamptz '${today} 00:00Z'`];

async function step(name, ...statements) {
  const begin = Date.now();
  let rows = 0;
  for (const sql of statements) rows += (await db.query(sql)).rowCount ?? 0;
  console.log(`${String(Date.now() - begin).padStart(6)} ms  ${name} (${rows.toLocaleString('en')} rows)`);
}

// Foreign keys and triggers are off while loading, which takes most of the time otherwise; verify.mjs checks every foreign key afterwards.
await step('settings',
  "SET session_replication_role = replica", "SET synchronous_commit = off", "SET work_mem = '192MB'", "SET maintenance_work_mem = '256MB'", "SET temp_buffers = '128MB'", "SET jit = off", "SET timezone = 'UTC'",
  // A repeatable number between 0 and 1 for a row and a purpose, and an id that starts with its time like the ids of the application.
  `CREATE FUNCTION pg_temp.r(n bigint, purpose bigint) RETURNS float8 LANGUAGE sql IMMUTABLE PARALLEL SAFE AS 'SELECT (hashint8extended(n, purpose) & 9007199254740991)::float8 / 9007199254740992'`,
  `CREATE FUNCTION pg_temp.id(at timestamptz, key text) RETURNS uuid LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$ SELECT (lpad(to_hex((extract(epoch FROM at) * 1000)::bigint), 12, '0') || '7' || substr(md5(key), 1, 3) || '8' || substr(md5(key), 4, 15))::uuid $$`,
  `CREATE FUNCTION pg_temp.at(day date, seconds float8) RETURNS timestamptz LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$ SELECT (day + make_interval(secs => seconds)) AT TIME ZONE 'Africa/Cairo' $$`);

const load = Array.from({ length: LOAD_USERS }, (_, i) => `load${String(i + 1).padStart(2, '0')}`);
const users = [['manager', 'MANAGER'], ['pharmacist', 'PHARMACIST'], ['pharmacist2', 'PHARMACIST'], ...[1, 2, 3, 4, 5].map((i) => [`cashier${i}`, 'CASHIER']), ['peak', 'CASHIER'],
  ['inventory', 'INVENTORY'], ['accountant', 'ACCOUNTANT'], ...load.map((name) => [name, 'CASHIER'])];
await step('users',
  'UPDATE identity.users SET must_change_password = false',
  `CREATE TEMP TABLE g_user AS SELECT pg_temp.id(${BASE}, 'user' || name) AS id, name, role, initcap('perf ' || name) AS full_name FROM (VALUES ${users.map(([n, r]) => `('${n}', '${r}')`).join(', ')}) AS v (name, role)`,
  `INSERT INTO identity.users (id, organization_id, email, full_name, password_hash, status, must_change_password, security_stamp, created_at, updated_at)
   SELECT g.id, ${O}, g.name || '@${email('x').split('@')[1]}', g.full_name, o.password_hash, 'Active', false, gen_random_uuid(), now(), now() FROM g_user g, identity.users o WHERE o.id = ${U}`,
  `INSERT INTO identity.user_roles (organization_id, user_id, role_id) SELECT ${O}, g.id, r.id FROM g_user g JOIN identity.roles r ON r.system_code = g.role`,
  `INSERT INTO identity.user_branches (organization_id, user_id, branch_id, is_default) SELECT ${O}, id, ${B}, true FROM g_user`);
const by = (name) => `(SELECT id FROM g_user WHERE name = '${name}')`;

await step('catalog',
  `INSERT INTO catalog.medicine_categories (id, organization_id, name_en, name_ar, normalized_name_en, normalized_name_ar, level)
   SELECT pg_temp.id(${BASE}, 'category' || n), ${O}, 'Group ' || n, 'مجموعه ' || n, 'group ' || n, 'مجموعه ' || n, 1 FROM generate_series(1, 20) n`,
  `INSERT INTO catalog.tax_categories (id, organization_id, code, name_en, rate_percent) VALUES (pg_temp.id(${BASE}, 'tax'), ${O}, 'VAT14', 'Test rate', 14)`,
  `INSERT INTO catalog.manufacturers (id, organization_id, name_en, normalized_name_en) SELECT pg_temp.id(${BASE}, 'manufacturer' || n), ${O}, 'Maker ' || n, 'maker ' || n FROM generate_series(1, 40) n`,
  `INSERT INTO catalog.active_ingredients (id, organization_id, name_en, normalized_name_en) SELECT pg_temp.id(${BASE}, 'ingredient' || n), ${O}, 'Substance' || n, 'substance' || n FROM generate_series(1, ${size.ingredients}) n`,
  // Names are two or three of 24 syllables, so many start alike; 40% have an Arabic name. 65% are sold without a prescription, 5% are controlled.
  `CREATE TEMP TABLE g_med AS
   WITH s AS (
     SELECT ARRAY['pan','vol','aug','cef','mox','ros','ven','dol','tar','zol','lor','ami','bru','fen','gly','met','xan','dex','sol','phe','car','tri','neo','ultra'] AS en,
            ARRAY['بن','فول','اوج','سيف','موك','روس','فين','دول','تار','زول','لور','امي','برو','فن','جلي','مت','زان','ديك','سول','في','كار','تري','نيو','الترا'] AS ar),
   m AS (
     SELECT n, pg_temp.id(${BASE}, 'medicine' || n) AS id, 'MED-' || lpad(n::text, 6, '0') AS code,
       en[1 + n % 24] || en[1 + (n / 24) % 24] || en[1 + (n / 576) % 24] || ' ' || (ARRAY['plus','forte','extra','retard','sr'])[1 + n % 5] || ' ' || n % 1000 AS en,
       CASE WHEN n % 5 < 2 THEN ar[1 + n % 24] || ar[1 + (n / 24) % 24] || ar[1 + (n / 576) % 24] || ' ' || n % 1000 END AS ar,
       en[1 + (n / 7) % 24] || en[1 + (n / 11) % 24] || 'ine' AS generic,
       CASE WHEN n % 20 < 13 THEN 'OTC' WHEN n % 20 < 19 THEN 'PrescriptionOnly' ELSE 'Controlled' END AS class,
       (ARRAY[1, 10, 20, 24, 30])[1 + (pg_temp.r(n, 1) * 5)::int % 5] AS pack_size, round((5 + pg_temp.r(n, 2) * 395)::numeric, 2) AS pack_price, n % 5 = 3 AS taxed
     FROM s, generate_series(1, ${size.medicines}) n)
   SELECT m.*, pack_size > 1 AND n % 3 <> 0 AS split, round(pack_price * 0.75, 4) AS pack_cost, CASE WHEN taxed THEN 14.00 ELSE 0.00 END AS rate, CASE WHEN taxed THEN 'VAT14' ELSE 'DEFAULT' END AS tax_code,
     row_number() OVER (PARTITION BY class ORDER BY pg_temp.r(n, 3)) AS rank, count(*) OVER (PARTITION BY class) AS of_class FROM m`,
  'CREATE UNIQUE INDEX ON g_med (class, rank)', 'CREATE UNIQUE INDEX ON g_med (n)', 'ANALYZE g_med',
  `INSERT INTO catalog.medicines (id, organization_id, code, trade_name_en, trade_name_ar, generic_name, normalized_name_en, normalized_name_ar, normalized_generic_name, search_text, category_id, manufacturer_id,
     dosage_form_id, tax_category_id, strength_text, pack_size, base_unit_name_en, base_unit_name_ar, allow_split_pack, prescription_class, last_purchase_cost, last_purchase_cost_at, created_by)
   SELECT id, ${O}, code, initcap(en), ar, initcap(generic), en, ar, generic, ' ' || concat_ws(' | ', en, ar, generic, 'substance' || 1 + n % ${size.ingredients}), pg_temp.id(${BASE}, 'category' || 1 + n % 20), pg_temp.id(${BASE}, 'manufacturer' || 1 + n % 40),
     (SELECT id FROM catalog.dosage_forms WHERE organization_id = ${O} AND code = 'TABLET'), (SELECT id FROM catalog.tax_categories t WHERE t.organization_id = ${O} AND t.code = g.tax_code), (n % 10 + 1) * 50 || ' mg', pack_size, 'tablet', 'قرص',
     split, class, round(pack_cost / pack_size, 4), now(), ${U} FROM g_med g`,
  `INSERT INTO catalog.medicine_ingredients (organization_id, medicine_id, active_ingredient_id, strength_value, strength_unit, sort_order) SELECT ${O}, id, pg_temp.id(${BASE}, 'ingredient' || 1 + n % ${size.ingredients}), (n % 10 + 1) * 50, 'mg', 1 FROM g_med`,
  `INSERT INTO catalog.medicine_prices (organization_id, medicine_id, pack_price, updated_by) SELECT ${O}, id, pack_price, ${U} FROM g_med`,
  `INSERT INTO catalog.medicine_price_history (id, organization_id, medicine_id, change_type, new_pack_price, changed_by) SELECT gen_random_uuid(), ${O}, id, 'Initial', pack_price, ${U} FROM g_med`,
  // Valid EAN-13 codes that start with 2: that range is for use inside a shop. Half of the medicines have an internal code too.
  `INSERT INTO catalog.medicine_barcodes (id, organization_id, medicine_id, code, normalized_code, format, is_primary, created_by)
   SELECT gen_random_uuid(), ${O}, id, twelve || digit, '0' || twelve || digit, 'Gtin', true, ${U} FROM (
     SELECT id, twelve, (10 - (SELECT sum(substr(twelve, i, 1)::int * CASE WHEN i % 2 = 0 THEN 3 ELSE 1 END) FROM generate_series(1, 12) i) % 10) % 10 AS digit FROM (SELECT id, '290' || lpad(n::text, 9, '0') AS twelve FROM g_med) t) c`,
  `INSERT INTO catalog.medicine_barcodes (id, organization_id, medicine_id, code, normalized_code, format, is_primary, created_by) SELECT gen_random_uuid(), ${O}, id, 'SHELF-' || n, 'SHELF-' || n, 'Internal', false, ${U} FROM g_med WHERE n % 2 = 0`,
  `INSERT INTO catalog.medicine_code_counters (organization_id, last_value) VALUES (${O}, ${size.medicines})`);

await step('suppliers, patients, prescribers',
  `INSERT INTO procurement.suppliers (id, organization_id, code, name_en, search_text, created_at, created_by, updated_at, updated_by)
   SELECT pg_temp.id(${BASE}, 'supplier' || n), ${O}, 'SUP-' || lpad(n::text, 5, '0'), 'Supplier ' || n, 'sup-' || lpad(n::text, 5, '0') || E'\\nsupplier ' || n, now(), ${U}, now(), ${U} FROM generate_series(1, ${size.suppliers}) n`,
  `INSERT INTO procurement.supplier_counters (organization_id, last_value) VALUES (${O}, ${size.suppliers})`,
  // Invented names. Every tenth patient has an allergy; the others are the patients of the generated sales, so no sale needs an acknowledgement.
  `CREATE TEMP TABLE g_patient AS
   WITH w AS (SELECT ARRAY['محمد','محمود','حسن','حسين','عمر','كريم','سمير','منير','طارق','جمال','نور','مريم','منال','سلوي','نجلاء','هند','Karim','Mona','Samir','Nour'] AS f, ARRAY['سالم','منصور','رشدي','كامل','فوزي','شريف','نبيل','عادل','سعيد','حمدي','Salem','Mansour','Kamel','Fawzy','Nabil'] AS l)
   SELECT n, pg_temp.id(${BASE}, 'patient' || n) AS id, f[1 + (pg_temp.r(n, 11) * 20)::int % 20] || ' ' || l[1 + (pg_temp.r(n, 12) * 15)::int % 15] || ' ' || l[1 + (pg_temp.r(n, 13) * 15)::int % 15] AS name FROM w, generate_series(1, ${size.patients}) n`,
  'CREATE UNIQUE INDEX ON g_patient (n)', 'ANALYZE g_patient',
  `INSERT INTO patients.patients (id, organization_id, patient_code, full_name, name_normalized, mobile_phone_e164, birth_year, gender, allergy_status, created_at, created_by, updated_at, updated_by)
   SELECT id, ${O}, 'PAT-' || lpad(n::text, 6, '0'), name, replace(lower(name), 'ء', ''), '+2010' || lpad(n::text, 8, '0'), 1940 + n % 70, CASE WHEN n % 2 = 0 THEN 'Male' ELSE 'Female' END,
     CASE WHEN n % 10 = 0 THEN 'HasAllergies' WHEN n % 3 = 0 THEN 'NoKnownAllergies' ELSE 'Unknown' END, now(), ${U}, now(), ${U} FROM g_patient`,
  `INSERT INTO patients.patient_counters (organization_id, last_value) VALUES (${O}, ${size.patients})`,
  `INSERT INTO patients.patient_consents (id, organization_id, patient_id, purpose, status, method, recorded_by, recorded_by_name, recorded_at) SELECT gen_random_uuid(), ${O}, id, 'MedicalDataStorage', 'Granted', 'Verbal', ${by('pharmacist')}, 'Perf Pharmacist', now() FROM g_patient WHERE n % 10 = 0`,
  `INSERT INTO patients.patient_allergies (id, organization_id, patient_id, active_ingredient_id, severity, source, recorded_by, recorded_by_name, recorded_at, updated_by, updated_at)
   SELECT gen_random_uuid(), ${O}, id, pg_temp.id(${BASE}, 'ingredient' || 1 + (n / 10 + k * 7) % ${size.ingredients}), 'Moderate', 'PatientReported', ${by('pharmacist')}, 'Perf Pharmacist', now(), ${by('pharmacist')}, now() FROM g_patient, generate_series(1, 2) k WHERE n % 10 = 0`,
  `INSERT INTO prescriptions.prescribers (id, organization_id, full_name, normalized_name, created_at, created_by, updated_at, updated_by) SELECT pg_temp.id(${BASE}, 'prescriber' || n), ${O}, 'Dr. Example ' || n, 'dr. example ' || n, now(), ${U}, now(), ${U} FROM generate_series(1, 200) n`);

const quarter = (day) => `((${day} - (${TODAY} - 365)) * 4 / 365)`;
await step('sales',
  // The peak session is two days ago. Everything ends yesterday, so that today belongs to the measurement.
  `CREATE TEMP TABLE g_sale AS
   SELECT s.*, pg_temp.id(at, 'sale' || n) AS id, CASE WHEN peak THEN 'peak' WHEN rx THEN 'pharmacist' ELSE 'cashier' || 1 + ((day - (${TODAY} - 365)) + (pg_temp.r(n, 22) * 3)::int % 3) % 5 END AS seller,
     NOT rx AND NOT peak AND n % 100 = 7 AS voided, NOT rx AND NOT peak AND n % 50 = 13 AS returned, NOT rx AND pg_temp.r(n, 23) < 0.08 AS discounted,
     CASE WHEN pg_temp.r(n, 24) < 0.75 THEN 'Cash' WHEN n % 50 = 13 OR pg_temp.r(n, 24) < 0.97 THEN 'Card' ELSE 'Mixed' END AS method,
     CASE WHEN rx OR n % 10 = 0 THEN p END AS patient_n
   FROM (SELECT n, day, peak, pg_temp.at(day, 32400 + pg_temp.r(n, 21) * 46800) AS at, NOT peak AND n % 14 = 0 AS rx, 1 + (pg_temp.r(n, 25) * (${size.patients} / 10 - 1))::int * 10 + n % 9 AS p
         FROM (SELECT n::bigint, n > ${size.sales} AS peak, CASE WHEN n > ${size.sales} THEN ${TODAY} - 2 ELSE ${TODAY} - 365 + ((n - 1) * 365 / ${size.sales})::int END AS day FROM generate_series(1::bigint, ${size.sales + size.peakSales}) n) d) s`,
  'CREATE UNIQUE INDEX ON g_sale (n)', 'ANALYZE g_sale',
  // Popular medicines are sold far more often than others. A medicine is on one line of a sale only.
  `CREATE TEMP TABLE g_line AS
   WITH picked AS (
     SELECT DISTINCT ON (s.n, m.n) s.n AS sale_n, s.day, s.at, s.discounted, s.rx, k, m.*, pg_temp.r(s.n * 10 + k, 32) AS a, pg_temp.r(s.n * 10 + k, 33) AS b
     FROM (SELECT s.*, k, c.class, 1 + floor(c.sold * 0.99 * power(pg_temp.r(s.n * 10 + k, 34), 2.5))::bigint AS rank
           FROM g_sale s JOIN (SELECT class, count(*) AS sold FROM g_med GROUP BY class) c ON c.class = CASE WHEN s.rx THEN 'PrescriptionOnly' ELSE 'OTC' END
           CROSS JOIN LATERAL generate_series(1, 1 + (power(pg_temp.r(s.n, 31), 1.5) * CASE WHEN s.rx THEN 3 ELSE 6 END)::int) k) s
     JOIN g_med m USING (class, rank) ORDER BY s.n, m.n, k),
   counted AS (
     SELECT p.*, row_number() OVER (PARTITION BY sale_n ORDER BY k) AS line_no, NOT (split AND a < 0.3) AS in_packs, CASE WHEN split AND a < 0.3 THEN 1 + floor(b * (pack_size - 1))::int WHEN b < 0.8 THEN 1 ELSE 2 END AS quantity FROM picked p),
   priced AS (
     SELECT c.*, CASE WHEN in_packs THEN quantity * pack_size ELSE quantity END AS units, CASE WHEN in_packs THEN pack_price ELSE round(pack_price / pack_size, 4) END AS unit_price FROM counted c),
   gross AS (SELECT p.*, round(unit_price * quantity, 2) AS gross FROM priced p),
   net AS (SELECT g.*, CASE WHEN discounted THEN round(gross * 0.05, 2) ELSE 0.00 END AS discount FROM gross g)
   SELECT sale_n, line_no, n AS med_n, id AS med_id, day, at, in_packs, quantity, units, unit_price, gross, discount, rate, tax_code, round((gross - discount) * rate / (100 + rate), 2) AS tax, gross - discount AS total,
     round(discount * 100 / (100 + rate), 2) AS discount_ex, pg_temp.id(at, 'line' || sale_n || '/' || line_no) AS id, pg_temp.id(at, 'allocation' || sale_n || '/' || line_no) AS allocation_id, ${quarter('day')} AS quarter FROM net`,
  'CREATE UNIQUE INDEX ON g_line (sale_n, line_no)', 'ANALYZE g_line',
  `CREATE TEMP TABLE g_total AS SELECT sale_n, sum(gross) AS gross, sum(discount) AS discount, sum(total) AS total, sum(tax) AS tax, sum(units) AS units, count(*) AS lines FROM g_line GROUP BY sale_n`,
  'CREATE UNIQUE INDEX ON g_total (sale_n)', 'ANALYZE g_total',
  // One line comes back, up to ten days later and never today.
  `CREATE TEMP TABLE g_return AS
   SELECT s.n, l.id AS line_id, l.allocation_id, l.med_n, l.quarter, l.units, l.total, l.tax, s.id AS sale_id, s.method, s.day, s.at, pg_temp.id(s.at, 'return' || s.n) AS id, pg_temp.id(s.at, 'returnline' || s.n) AS return_line_id,
     'cashier' || 1 + (s.day - (${TODAY} - 365)) % 5 AS seller, CASE WHEN s.day > ${TODAY} - 4 THEN 'PendingInspection' WHEN s.n % 250 = 13 THEN 'Discarded' ELSE 'Restocked' END AS disposition, l.units = t.units AS whole
   FROM (SELECT n, id, method, back AS day, pg_temp.at(back, 43200 + pg_temp.r(n, 42) * 28800) AS at FROM (SELECT *, day + 1 + (pg_temp.r(n, 41) * 9)::int AS back FROM g_sale WHERE returned) r) s
   JOIN g_line l ON l.sale_n = s.n AND l.line_no = 1 JOIN g_total t ON t.sale_n = s.n WHERE s.day < ${TODAY}`,
  'ANALYZE g_return');

await step('batches',
  // One batch for each medicine and quarter: what was sold of it and, for some, a rest. The first is an opening balance, the others are
  // received up to 60 days before their quarter. Batch 100 and above: the 20 medicines with 50 batches that can be sold.
  `CREATE TEMP TABLE g_batch AS
   WITH sold AS (SELECT l.med_n, l.quarter, sum(l.units) AS units FROM g_line l GROUP BY 1, 2),
   planned AS (
     SELECT m.*, q, ${TODAY} - 365 + ceil(q * 365 / 4.0)::int AS starts, COALESCE(s.units, 0) AS sold,
       ceil(COALESCE(s.units, 0)::numeric / m.pack_size)::int + CASE WHEN q = 3 THEN 5 + (pg_temp.r(m.n, 51) * 35)::int WHEN pg_temp.r(m.n * 4 + q, 52) < 0.3 THEN 1 + (pg_temp.r(m.n * 4 + q, 53) * 2)::int WHEN s.units IS NULL THEN 1 ELSE 0 END AS packs
     FROM g_med m CROSS JOIN generate_series(0, 3) q LEFT JOIN sold s ON s.med_n = m.n AND s.quarter = q
     UNION ALL SELECT m.*, 100 + k, ${TODAY} - 365, 0, 20 FROM g_med m, generate_series(1, 50) k WHERE class = 'OTC' AND rank > of_class - 20),
   dated AS (
     SELECT p.*, CASE WHEN q IN (1, 2, 3) THEN starts - 1 - (pg_temp.r(n * 4 + q, 54) * 59)::int ELSE ${TODAY} - 366 END AS arrival,
       CASE q WHEN 0 THEN ${TODAY} - 60 + (pg_temp.r(n, 55) * 180)::int WHEN 1 THEN ${TODAY} + 60 + (pg_temp.r(n, 56) * 240)::int WHEN 2 THEN ${TODAY} + 200 + (pg_temp.r(n, 57) * 400)::int WHEN 3 THEN ${TODAY} + 400 + (pg_temp.r(n, 58) * 500)::int
         ELSE ${TODAY} + 200 + (q - 100) * 10 END AS expiry FROM planned p),
   costed AS (SELECT d.*, CASE WHEN q IN (1, 2, 3) AND n % 10 = 0 THEN packs / 10 ELSE 0 END AS bonus FROM dated d)
   SELECT n AS med_n, id AS med_id, q, pack_size, packs, bonus, packs * pack_size AS units, sold, expiry, arrival, pack_cost, pg_temp.at(arrival, 28800) AS at, 'P' || lpad(n::text, 5, '0') || '-' || q AS number,
     pg_temp.id(pg_temp.at(arrival, 28800), 'batch' || n || '/' || q) AS id, pg_temp.id(pg_temp.at(arrival, 28800), 'inbound' || n || '/' || q) AS line_id, round((packs - bonus) * pack_cost, 2) AS net,
     CASE WHEN q IN (1, 2, 3) THEN round(round((packs - bonus) * pack_cost, 2) / (packs * pack_size), 4) ELSE round(pack_cost / pack_size, 4) END AS unit_cost,
     CASE WHEN q IN (1, 2, 3) THEN 1 + ((arrival - date '2000-01-01') * 4 + n % 4) % ${size.suppliers} END AS supplier,
     CASE WHEN q NOT IN (1, 2, 3) THEN (row_number() OVER (PARTITION BY q IN (1, 2, 3) ORDER BY n, q) - 1) / 5000 END AS document
   FROM costed`,
  'CREATE UNIQUE INDEX ON g_batch (med_n, q)', 'ANALYZE g_batch',
  // Every movement in the order of its time, with its position in the ledger of the batch and the balance after it.
  `CREATE TEMP TABLE g_move AS
   SELECT x.*, b.id AS batch_id, b.med_id, b.unit_cost, row_number() OVER w AS sequence, sum(delta) OVER w AS balance FROM (
     SELECT med_n, q, CASE WHEN supplier IS NULL THEN 'OpeningBalance' ELSE 'Receipt' END AS type, units AS delta, at, arrival AS day, 0 AS turn, line_id,
       CASE WHEN supplier IS NULL THEN pg_temp.id(at, 'opening' || document) ELSE pg_temp.id(at, 'receipt' || arrival || '/' || supplier) END AS document_id, CASE WHEN supplier IS NULL THEN 'OpeningBalance' ELSE 'GoodsReceipt' END AS document_type, 'inventory' AS who FROM g_batch
     UNION ALL SELECT l.med_n, l.quarter, 'Sale', -l.units, l.at, l.day, 1, l.id, s.id, 'Sale', s.seller FROM g_line l JOIN g_sale s ON s.n = l.sale_n
     UNION ALL SELECT l.med_n, l.quarter, 'SaleVoid', l.units, l.at + interval '5 minutes', l.day, 2, l.id, s.id, 'Sale', 'manager' FROM g_line l JOIN g_sale s ON s.n = l.sale_n WHERE s.voided
     UNION ALL SELECT med_n, quarter, 'SalesReturn', units, at + interval '1 hour', day, 3, return_line_id, id, 'SalesReturn', 'pharmacist' FROM g_return WHERE disposition = 'Restocked') x
   JOIN g_batch b USING (med_n, q) WINDOW w AS (PARTITION BY b.id ORDER BY x.at, x.turn, x.line_id)`,
  'ANALYZE g_move',
  `CREATE TEMP TABLE g_left AS SELECT batch_id, sum(delta) AS on_hand, count(*) AS movements, max(at) AS at FROM g_move GROUP BY batch_id`,
  `INSERT INTO inventory.batches (id, organization_id, branch_id, medicine_id, batch_number, expiry_date, unit_cost, supplier_id, status, created_at, created_by, near_expiry_reported_on, expired_reported_on)
   SELECT b.id, ${O}, ${B}, med_id, number, expiry, unit_cost, CASE WHEN supplier IS NOT NULL THEN pg_temp.id(${BASE}, 'supplier' || supplier) END, CASE WHEN expiry <= ${TODAY} THEN 'Expired' WHEN on_hand = 0 THEN 'Depleted' ELSE 'Active' END, b.at, ${by('inventory')},
     CASE WHEN expiry <= ${TODAY} + 90 THEN ${TODAY} - 1 END, CASE WHEN expiry <= ${TODAY} THEN ${TODAY} - 1 END FROM g_batch b JOIN g_left l ON l.batch_id = b.id ORDER BY b.at, b.id`,
  `INSERT INTO inventory.batch_balances (batch_id, organization_id, branch_id, medicine_id, on_hand, last_movement_sequence, updated_at) SELECT b.id, ${O}, ${B}, med_id, on_hand, movements, l.at FROM g_batch b JOIN g_left l ON l.batch_id = b.id ORDER BY b.id`,
  `INSERT INTO inventory.stock_movements (id, organization_id, branch_id, medicine_id, batch_id, batch_sequence, type, quantity_delta, balance_after, unit_cost, source_document_type, source_document_id, source_line_id, occurred_at, business_date, user_id, correlation_id)
   SELECT pg_temp.id(m.at, 'movement' || batch_id || sequence), ${O}, ${B}, med_id, batch_id, sequence, type, delta, balance, unit_cost, document_type, document_id, line_id, m.at, day, u.id, 'generated' FROM g_move m JOIN g_user u ON u.name = m.who ORDER BY m.at, m.turn, sequence`);

const number = (type, day, order) => `'${BRANCH_CODE}-${type}-' || extract(year FROM ${day}) || '-' || lpad((row_number() OVER (PARTITION BY extract(year FROM ${day}) ORDER BY ${order}))::text, 6, '0')`;
const day0 = `${TODAY} - 366`;
await step('opening balances and receipts',
  `INSERT INTO inventory.stock_documents (id, organization_id, branch_id, type, number, status, value_amount, created_at, created_by, submitted_at, submitted_by)
   SELECT d.id, ${O}, ${B}, 'OpeningBalance', ${number('OPB', day0, 'document')}, 'Posted', value, at, ${U}, at, ${U} FROM (
     SELECT pg_temp.id(at, 'opening' || document) AS id, document, at, round(sum(units * unit_cost), 2) AS value FROM g_batch WHERE supplier IS NULL GROUP BY document, at) d`,
  `INSERT INTO inventory.stock_document_lines (id, organization_id, document_id, line_no, medicine_id, direction, batch_number, expiry_date, unit_cost, pack_size, quantity)
   SELECT line_id, ${O}, pg_temp.id(at, 'opening' || document), row_number() OVER (PARTITION BY document ORDER BY med_n, q), med_id, 'Increase', number, expiry, unit_cost, pack_size, units FROM g_batch WHERE supplier IS NULL`,
  `CREATE TEMP TABLE g_receipt AS SELECT pg_temp.id(at, 'receipt' || arrival || '/' || supplier) AS id, arrival, supplier, at, sum(net) AS net, count(*) AS lines FROM g_batch WHERE supplier IS NOT NULL GROUP BY arrival, supplier, at`,
  `INSERT INTO procurement.goods_receipts (id, organization_id, branch_id, supplier_id, status, number, supplier_delivery_date, total_net_amount, business_date, posted_at, posted_by, created_at, created_by, updated_at, updated_by)
   SELECT r.id, ${O}, ${B}, pg_temp.id(${BASE}, 'supplier' || supplier), 'Posted', ${number('RCV', 'arrival', 'at, supplier')}, arrival, net, arrival, at, u.id, at, u.id, at, u.id FROM g_receipt r, g_user u WHERE u.name = 'inventory'`,
  `INSERT INTO procurement.goods_receipt_lines (id, organization_id, goods_receipt_id, line_no, medicine_id, pack_size, batch_number, expiry_date, paid_packs, bonus_packs, unit_cost_per_pack, discount_percent, gross_amount, discount_amount, net_amount,
     received_base_units, effective_unit_cost, batch_id, remaining_shelf_life_days)
   SELECT line_id, ${O}, pg_temp.id(at, 'receipt' || arrival || '/' || supplier), row_number() OVER (PARTITION BY arrival, supplier ORDER BY med_n), med_id, pack_size, number, expiry, packs - bonus, bonus, pack_cost, 0, net, 0, net, units, unit_cost, id, expiry - arrival
   FROM g_batch WHERE supplier IS NOT NULL`);

await step('cash sessions',
  `CREATE TEMP TABLE g_session AS
   SELECT day, seller, u.id AS user_id, u.full_name, pg_temp.at(day, 30600) AS opened, pg_temp.at(day, 84600) AS closed, pg_temp.id(pg_temp.at(day, 30600), 'session' || day || seller) AS id
   FROM (SELECT day, seller FROM g_sale UNION SELECT day, seller FROM g_return) s JOIN g_user u ON u.name = s.seller`,
  'CREATE UNIQUE INDEX ON g_session (day, seller)', 'ANALYZE g_session',
  `CREATE TEMP TABLE g_paid AS
   SELECT s.n, s.id AS sale_id, s.at, s.day, s.seller, s.voided, p.sequence, p.method, p.amount, pg_temp.id(s.at, 'payment' || s.n || '/' || p.sequence) AS id FROM g_sale s JOIN g_total t ON t.sale_n = s.n
   CROSS JOIN LATERAL (SELECT 1 AS sequence, CASE WHEN s.method = 'Cash' THEN 'Cash' ELSE 'Card' END AS method, CASE WHEN s.method = 'Mixed' THEN round(t.total / 2, 2) ELSE t.total END AS amount UNION ALL SELECT 2, 'Cash', t.total - round(t.total / 2, 2) WHERE s.method = 'Mixed') p`,
  `CREATE TEMP TABLE g_cash AS
   SELECT id AS session_id, user_id, 'OpeningFloat' AS type, 500.00 AS amount, 'CashSession' AS source, id AS source_id, day, opened AS at FROM g_session
   UNION ALL SELECT k.id, k.user_id, 'SaleCash', p.amount, 'Sale', p.sale_id, p.day, p.at FROM g_paid p JOIN g_session k USING (day, seller) WHERE method = 'Cash'
   UNION ALL SELECT k.id, ${by('manager')}, 'SaleVoid', -p.amount, 'Sale', p.sale_id, p.day, p.at + interval '5 minutes' FROM g_paid p JOIN g_session k USING (day, seller) WHERE method = 'Cash' AND voided
   UNION ALL SELECT k.id, k.user_id, 'RefundCash', -r.total, 'SalesReturn', r.id, r.day, r.at FROM g_return r JOIN g_session k USING (day, seller) WHERE method = 'Cash'`,
  `INSERT INTO sales.cash_sessions (id, organization_id, branch_id, user_id, user_name, status, opened_at, opening_business_date, opening_float, closed_at, closed_by_user_id, closed_by_name, closing_type, counted_cash, expected_cash, variance)
   SELECT id, ${O}, ${B}, user_id, full_name, 'Closed', opened, day, 500, closed, user_id, full_name, 'Normal', expected - short, expected, -short FROM (
     SELECT k.*, c.expected, CASE WHEN pg_temp.r(k.day - date '2000-01-01', 61) < 0.2 THEN 3.00 ELSE 0.00 END AS short FROM g_session k JOIN (SELECT session_id, sum(amount) AS expected FROM g_cash GROUP BY session_id) c ON c.session_id = k.id) k ORDER BY opened, id`,
  `INSERT INTO sales.cash_movements (id, organization_id, branch_id, cash_session_id, type, amount, source_document_type, source_document_id, business_date, occurred_at, user_id)
   SELECT pg_temp.id(at, 'cash' || type || source_id), ${O}, ${B}, session_id, type, amount, source, source_id, day, at, user_id FROM g_cash ORDER BY at`);

await step('invoices',
  `ALTER TABLE g_sale ADD COLUMN number text, ADD COLUMN rx_number text`,
  `UPDATE g_sale s SET number = x.number FROM (SELECT n, ${number('INV', 'day', 'at, n')} AS number FROM g_sale) x WHERE x.n = s.n`,
  `INSERT INTO sales.sales (id, organization_id, branch_id, invoice_number, status, business_date, completed_at, cashier_user_id, cashier_name, cash_session_id, prices_include_tax, gross_amount, line_discount_total, invoice_discount_amount,
     net_amount, tax_amount, total_amount, discount_percent, seller, voided_at, voided_by_user_id, void_reason, patient_id, patient_name)
   SELECT s.id, ${O}, ${B}, s.number, CASE WHEN s.voided THEN 'Voided' WHEN r.whole THEN 'Returned' WHEN r.n IS NOT NULL THEN 'PartiallyReturned' ELSE 'Completed' END, s.day, s.at, k.user_id, k.full_name, k.id, true, t.gross, t.discount, 0, t.total - t.tax, t.tax, t.total,
     CASE WHEN s.discounted THEN 5 ELSE 0 END, '{"name_ar":"صيدلية القياس","legal_name":"Measurement Pharmacy","branch_name_ar":"فرع القياس"}',
     CASE WHEN s.voided THEN s.at + interval '5 minutes' END, CASE WHEN s.voided THEN ${by('manager')} END, CASE WHEN s.voided THEN 'Wrong medicine scanned' END, p.id, p.name
   FROM g_sale s JOIN g_total t ON t.sale_n = s.n JOIN g_session k USING (day, seller) LEFT JOIN g_return r ON r.n = s.n LEFT JOIN g_patient p ON p.n = s.patient_n ORDER BY s.at, s.n`,
  `INSERT INTO sales.payments (id, organization_id, sale_id, sequence, method, amount, tendered_amount, change_amount, terminal_reference, created_at, created_by)
   SELECT p.id, ${O}, sale_id, sequence, method, amount, CASE WHEN method = 'Cash' THEN amount END, CASE WHEN method = 'Cash' THEN 0 END, CASE WHEN method = 'Card' THEN 'T' || lpad(n::text, 8, '0') END, at, u.id FROM g_paid p JOIN g_user u ON u.name = p.seller ORDER BY at, n, sequence`,
  `INSERT INTO sales.payments (id, organization_id, sale_id, sequence, method, amount, reversal_of_payment_id, created_at, created_by)
   SELECT gen_random_uuid(), ${O}, sale_id, sequence + count(*) OVER (PARTITION BY sale_id), method, -amount, id, at + interval '5 minutes', ${by('manager')} FROM g_paid WHERE voided`);

await step('prescriptions',
  // One prescription for each sale of the pharmacist, dispensed completely, and others in every other status.
  `CREATE TEMP TABLE g_rx AS
   SELECT x.*, pg_temp.id(created, 'rx' || key) AS id, ${number('RX', 'day', 'created, key')} AS number FROM (
     SELECT 's' || n AS key, n AS sale_n, day, at - interval '10 minutes' AS created, 'FullyDispensed' AS status, patient_n, 1 + n % 200 AS prescriber FROM g_sale WHERE rx
     UNION ALL SELECT 'o' || n, NULL, day, pg_temp.at(day, 36000 + n * 10), CASE WHEN n % 20 = 0 THEN 'Cancelled' WHEN day + 30 < ${TODAY} THEN 'Expired' ELSE (ARRAY['Verified', 'PendingVerification', 'Draft'])[1 + n % 3] END, 1 + n % 1000 * 10, 1 + n % 200
       FROM (SELECT n::bigint AS n, ${TODAY} - 1 - (pg_temp.r(n, 71) * CASE WHEN n % 2 = 0 THEN 28 ELSE 360 END)::int AS day FROM generate_series(1, ${size.openPrescriptions}) n) o) x`,
  'CREATE UNIQUE INDEX ON g_rx (sale_n)', 'ANALYZE g_rx',
  `INSERT INTO prescriptions.prescriptions (id, organization_id, branch_id, number, status, patient_id, prescriber_id, prescriber_name_snapshot, prescription_date, validity_days, expires_on, verified_by, verified_at, checklist_version, checklist_acknowledgements,
     cancel_reason, cancelled_by, cancelled_at, created_at, created_by, updated_at, updated_by)
   SELECT x.id, ${O}, ${B}, number, status, p.id, pg_temp.id(${BASE}, 'prescriber' || prescriber), 'Dr. Example ' || prescriber, day, 30, day + 30, CASE WHEN ok THEN u.id END, CASE WHEN ok THEN created + interval '5 minutes' END, CASE WHEN ok THEN 1 END,
     CASE WHEN ok THEN '{"prescriberAndDateLegible":true,"patientIdentityMatches":true,"attachmentMatchesItems":false}'::jsonb END, CASE WHEN status = 'Cancelled' THEN 'Entered by mistake' END, CASE WHEN status = 'Cancelled' THEN u.id END,
     CASE WHEN status = 'Cancelled' THEN created + interval '5 minutes' END, created, u.id, created + interval '5 minutes', u.id
   FROM (SELECT *, status IN ('Verified', 'FullyDispensed') AS ok FROM g_rx) x JOIN g_patient p ON p.n = x.patient_n, g_user u WHERE u.name = 'pharmacist' ORDER BY created`,
  `INSERT INTO prescriptions.prescription_status_history (id, organization_id, branch_id, prescription_id, from_status, to_status, changed_by, changed_by_name, changed_at)
   SELECT gen_random_uuid(), ${O}, ${B}, x.id, h.a, h.b, CASE WHEN h.b <> 'Expired' THEN u.id END, CASE WHEN h.b <> 'Expired' THEN u.full_name END, CASE WHEN h.b = 'Expired' THEN pg_temp.at(day + 31, 7200) WHEN h.b = 'FullyDispensed' THEN created + interval '10 minutes' ELSE created + make_interval(mins => k) END
   FROM g_rx x, g_user u, LATERAL (VALUES (0, NULL, 'Draft', true), (2, 'Draft', 'PendingVerification', status IN ('PendingVerification', 'Verified', 'FullyDispensed')), (5, 'PendingVerification', 'Verified', status IN ('Verified', 'FullyDispensed')),
     (10, 'Verified', 'FullyDispensed', status = 'FullyDispensed'), (5, 'Draft', 'Cancelled', status = 'Cancelled'), (11, 'Draft', 'Expired', status = 'Expired')) h (k, a, b, applies) WHERE u.name = 'pharmacist' AND applies ORDER BY created, k`,
  `INSERT INTO prescriptions.prescription_items (id, organization_id, branch_id, prescription_id, line_no, medicine_id, dosage, frequency, prescribed_quantity, prescribed_unit, prescribed_quantity_base_units, dispensed_quantity_base_units)
   SELECT pg_temp.id(created, 'rxitem' || sale_n || '/' || line_no), ${O}, ${B}, x.id, line_no, med_id, '1 tablet', 'Daily', quantity, CASE WHEN in_packs THEN 'Pack' ELSE 'BaseUnit' END, units, units FROM g_rx x JOIN g_line l USING (sale_n)
   UNION ALL SELECT gen_random_uuid(), ${O}, ${B}, x.id, k, m.id, '1 tablet', 'Daily', 1, 'Pack', m.pack_size, 0 FROM g_rx x CROSS JOIN generate_series(1, 3) k JOIN g_med m ON m.class = 'PrescriptionOnly' AND m.rank = 1 + (abs(hashtext(x.key)) + k * 17) % 2000 % of_class WHERE sale_n IS NULL`,
  `INSERT INTO sales.sale_lines (id, organization_id, branch_id, sale_id, line_number, cart_line, medicine_id, medicine_name_en, medicine_name_ar, is_rx_only, is_controlled, unit, pack_size, base_unit_name_en, base_unit_name_ar, quantity, quantity_base_units, unit_price,
     gross_amount, line_discount_amount, invoice_discount_share, discount_amount_ex_tax, net_amount, tax_category_code, tax_rate_percent, tax_amount, total_amount, returned_quantity_base_units, prescription_item_id, prescription_number, prescription_remaining_base_units)
   SELECT l.id, ${O}, ${B}, s.id, line_no, line_no - 1, l.med_id, initcap(m.en), m.ar, m.class <> 'OTC', false, CASE WHEN in_packs THEN 'Pack' ELSE 'BaseUnit' END, m.pack_size, 'tablet', 'قرص', quantity, l.units, unit_price, l.gross, l.discount, 0, discount_ex, l.total - l.tax,
     l.tax_code, l.rate, l.tax, l.total, CASE WHEN r.line_id IS NOT NULL THEN l.units ELSE 0 END, CASE WHEN x.id IS NOT NULL THEN pg_temp.id(x.created, 'rxitem' || l.sale_n || '/' || line_no) END, x.number, CASE WHEN x.id IS NOT NULL THEN 0 END
   FROM g_line l JOIN g_sale s ON s.n = l.sale_n JOIN g_med m ON m.n = l.med_n LEFT JOIN g_return r ON r.line_id = l.id LEFT JOIN g_rx x ON x.sale_n = l.sale_n ORDER BY s.at, s.n, line_no`,
  `INSERT INTO sales.sale_line_allocations (id, organization_id, sale_line_id, batch_id, batch_number, expiry_date, quantity_base_units, unit_cost, returned_quantity_base_units, restocked_quantity_base_units)
   SELECT l.allocation_id, ${O}, l.id, b.id, b.number, b.expiry, l.units, b.unit_cost, CASE WHEN r.line_id IS NOT NULL THEN l.units ELSE 0 END, CASE WHEN r.disposition = 'Restocked' THEN l.units ELSE 0 END
   FROM g_line l JOIN g_batch b ON b.med_n = l.med_n AND b.q = l.quarter LEFT JOIN g_return r ON r.line_id = l.id ORDER BY l.at, l.sale_n, l.line_no`,
  `INSERT INTO prescriptions.dispensing_records (id, organization_id, branch_id, prescription_id, prescription_item_id, sale_id, sale_number, sale_line_id, sale_line_allocation_id, batch_id, batch_number, expiry_date, medicine_id, quantity_base_units,
     pharmacist_user_id, pharmacist_name, dispensed_at, business_date)
   SELECT pg_temp.id(l.at, 'dispensed' || l.id), ${O}, ${B}, x.id, pg_temp.id(x.created, 'rxitem' || l.sale_n || '/' || line_no), s.id, s.number, l.id, l.allocation_id, b.id, b.number, b.expiry, l.med_id, l.units, u.id, u.full_name, l.at, l.day
   FROM g_rx x JOIN g_sale s ON s.n = x.sale_n JOIN g_line l ON l.sale_n = x.sale_n JOIN g_batch b ON b.med_n = l.med_n AND b.q = l.quarter, g_user u WHERE u.name = 'pharmacist' ORDER BY l.at, l.line_no`,
  `INSERT INTO patients.patient_access_logs (id, organization_id, patient_id, user_id, user_name, branch_id, access_type, data_categories, endpoint, trace_id, occurred_at)
   SELECT gen_random_uuid(), ${O}, p.id, u.id, u.full_name, ${B}, 'AllergyCheck', ARRAY['AllergyStatus', 'Allergies'], 'POST /api/v1/branches/{branchId}/sales', 'generated', s.at FROM g_sale s JOIN g_patient p ON p.n = s.patient_n JOIN g_user u ON u.name = s.seller ORDER BY s.at`);

await step('returns',
  'ALTER TABLE g_return ADD COLUMN number text',
  `UPDATE g_return r SET number = x.number FROM (SELECT n, ${number('RET', 'day', 'at, n')} AS number FROM g_return) x WHERE x.n = r.n`,
  `INSERT INTO sales.sales_returns (id, organization_id, branch_id, sale_id, status, return_number, business_date, reason, out_of_window, refund_total, tax_refund_total, created_at, created_by, created_by_name, completed_at, cash_session_id)
   SELECT r.id, ${O}, ${B}, sale_id, 'Completed', r.number, r.day, 'Customer changed mind', false, total, tax, at, k.user_id, k.full_name, at, k.id FROM g_return r JOIN g_session k USING (day, seller) ORDER BY at`,
  `INSERT INTO sales.sales_return_lines (id, organization_id, sales_return_id, line_number, sale_line_id, sale_line_allocation_id, batch_id, quantity_base_units, refund_amount, tax_refund_amount, unit_cost, disposition, disposition_at, disposition_business_date, disposition_by)
   SELECT r.return_line_id, ${O}, r.id, 1, r.line_id, r.allocation_id, b.id, r.units, total, tax, b.unit_cost, disposition, CASE WHEN disposition <> 'PendingInspection' THEN r.at + interval '1 hour' END, CASE WHEN disposition <> 'PendingInspection' THEN day END,
     CASE WHEN disposition <> 'PendingInspection' THEN ${by('pharmacist')} END FROM g_return r JOIN g_batch b ON b.med_n = r.med_n AND b.q = r.quarter ORDER BY r.at`,
  `INSERT INTO sales.refunds (id, organization_id, branch_id, sales_return_id, sequence, method, amount, terminal_reference, cash_session_id, created_at, created_by)
   SELECT pg_temp.id(at, 'refund' || n), ${O}, ${B}, r.id, 1, method, r.total, CASE WHEN method = 'Card' THEN 'R' || lpad(n::text, 8, '0') END, k.id, at, k.user_id FROM g_return r JOIN g_session k USING (day, seller) ORDER BY at`);

await step('audit, notifications, reorder levels',
  `INSERT INTO platform.audit_logs (id, organization_id, branch_id, actor_user_id, action, entity_type, entity_id, after_json, correlation_id, occurred_at)
   SELECT gen_random_uuid(), ${O}, ${B}, actor, action, entity, entity_id, after, 'generated', at FROM (
     SELECT u.id AS actor, 'SALES.SALE_COMPLETED' AS action, 'Sale' AS entity, s.id AS entity_id, jsonb_build_object('invoiceNumber', s.number, 'totalAmount', t.total, 'lines', t.lines) AS after, s.at FROM g_sale s JOIN g_total t ON t.sale_n = s.n JOIN g_user u ON u.name = s.seller
     UNION ALL SELECT ${by('manager')}, 'SALES.SALE_VOIDED', 'Sale', s.id, jsonb_build_object('invoiceNumber', s.number, 'reason', 'Wrong medicine scanned'), s.at + interval '5 minutes' FROM g_sale s WHERE voided
     UNION ALL SELECT u.id, 'SALES.RETURN_COMPLETED', 'SalesReturn', r.id, jsonb_build_object('returnNumber', r.number, 'refundTotal', r.total), r.at FROM g_return r JOIN g_user u ON u.name = r.seller
     UNION ALL SELECT u.id, 'SALES.REFUND_ISSUED', 'Refund', pg_temp.id(at, 'refund' || n), jsonb_build_object('returnNumber', r.number, 'amount', r.total), r.at FROM g_return r JOIN g_user u ON u.name = r.seller
     UNION ALL SELECT ${by('pharmacist')}, 'SALES.RETURN_DISPOSITION_SET', 'SalesReturnLine', return_line_id, jsonb_build_object('disposition', disposition), at + interval '1 hour' FROM g_return WHERE disposition <> 'PendingInspection'
     UNION ALL SELECT ${by('inventory')}, 'PROCUREMENT.RECEIPT_POSTED', 'GoodsReceipt', id, jsonb_build_object('lineCount', lines, 'totalNetAmount', net), at FROM g_receipt
     UNION ALL SELECT ${by('pharmacist')}, 'PRESCRIPTIONS.CREATED', 'Prescription', id, jsonb_build_object('itemCount', 3), created FROM g_rx
     UNION ALL SELECT user_id, 'SALES.CASH_SESSION_CLOSED', 'CashSession', id, '{}', closed FROM g_session) a ORDER BY at`,
  `INSERT INTO platform.notifications (id, organization_id, branch_id, type, parameters, entity_type, entity_id, created_at)
   SELECT pg_temp.id(now() - make_interval(mins => i * 8), 'notification' || i), ${O}, ${B}, 'LOW_STOCK', jsonb_build_object('medicineName', m.en, 'sellableQty', 1, 'reorderMin', 5), 'Medicine', m.id, now() - make_interval(mins => i * 8) FROM generate_series(1, ${size.notifications}) i JOIN g_med m ON m.n = 1 + i % ${size.medicines}`,
  `INSERT INTO platform.notification_recipients (organization_id, notification_id, user_id, status, created_at, read_at) SELECT ${O}, id, ${by('manager')}, CASE WHEN created_at < now() - interval '2 days' THEN 'Read' ELSE 'Unread' END, created_at, CASE WHEN created_at < now() - interval '2 days' THEN created_at + interval '1 hour' END FROM platform.notifications`,
  `INSERT INTO inventory.reorder_settings (organization_id, branch_id, medicine_id, min_quantity, max_quantity, updated_at, updated_by) SELECT ${O}, ${B}, id, 3, 500, now(), ${U} FROM g_med WHERE class = 'OTC' AND rank <= 500`);

await step('document numbers',
  ...[['sales.sales', 'invoice_number'], ['sales.sales_returns', 'return_number'], ['procurement.goods_receipts', 'number'], ['prescriptions.prescriptions', 'number'], ['inventory.stock_documents', 'number']].map(([t, c]) =>
    `INSERT INTO org.document_sequences (organization_id, branch_id, doc_type, year, last_value) SELECT ${O}, ${B}, split_part(${c}, '-', 2), split_part(${c}, '-', 3)::int, max(split_part(${c}, '-', 4)::int) FROM ${t} WHERE ${c} IS NOT NULL GROUP BY 3, 4`));

await step('statistics', 'VACUUM ANALYZE');
await db.end();
console.log(`Generated in ${Math.round((Date.now() - started) / 1000)} s.`);
process.exitCode = (await verify()) ? 0 : 1;
