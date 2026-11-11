// Deferred-scope items shared by gen-scope-notes.mjs and gen-test-cases.mjs.
// Source of truth for the narrative is docs/roadmap/DEFERRED-SCOPE.md; keep ids in sync.
export const ITEMS = [
  { id: 'D-01', name: 'Multiple organizations / platform administration',
    re: /platform admin|PlatformUser|support access|SupportAccessGrant|support grant|self-signup|self-service (organization )?sign-up|organization data export|provision(ing)? (of )?(an |the )?organization|multi-organization|new organization/i,
    note: 'only one organization exists in the first release (created by the bootstrap command); platform administration, support grants, self-signup and per-organization export are added back with D-01.' },
  { id: 'D-02', name: 'PostgreSQL row-level security (RLS)',
    re: /row-level security|\bRLS\b/i,
    note: 'RLS is not enabled in the first release; the EF Core global filter on `OrganizationId` stays and the column stays on every table. Added back with D-02 before a second organization is onboarded.' },
  { id: 'D-03', name: 'Cross-organization isolation checks (CS-08, 404)',
    re: /CS-08|another organization|other organization|foreign organization|cross-organization|other tenant/i,
    note: 'checks that another organization\'s data returns 404 are deferred, because there is no second organization. The cross-**branch** checks (CS-07, 403) and permission checks stay. Implement these checks together with D-01.' },
  { id: 'D-04', name: 'Subscriptions and billing', re: /\bSubscription\b/, note: 'subscriptions and plans are not built (D-04).' },
  { id: 'D-05', name: 'Docker / Testcontainers',
    re: /Testcontainers|Docker|container image/i,
    note: 'no containers in the first release; tests run against a locally installed PostgreSQL 17 using a configured connection string and a per-run test database (D-05).' },
  { id: 'D-06', name: 'MinIO / S3 object storage',
    re: /MinIO|\bS3\b|S3-compatible|pre-signed/i,
    note: 'files are stored in a private server folder behind `IFileStorage` and served only through authorized API endpoints; pre-signed object-store URLs come with D-06.' },
  { id: 'D-09', name: 'SignalR real-time delivery',
    re: /SignalR|real-time/i,
    note: 'no real-time channel in the first release; the client refreshes on page load and by polling (D-09).' },
  { id: 'D-10', name: 'Multi-factor authentication',
    re: /\bMFA\b|TOTP|multi-factor/i,
    note: 'MFA is added before the system is exposed outside the pharmacy network (D-10).' },
  { id: 'D-11', name: 'Audit hash chain and verification',
    re: /hash chain|hash-chain|sealer|sealed_|sealing|chain head/i,
    note: 'the first release keeps an append-only audit log without the hash chain, sealer and verification endpoint (D-11).' },
  { id: 'D-12', name: 'Signing-key rotation schedule',
    re: /signing key|key rotation|ES256|key ring/i,
    note: 'one signing key held in configuration, rotated manually (D-12).' },
  { id: 'D-13', name: 'Transactional outbox / asynchronous integration events',
    re: /outbox/i,
    note: 'events are published in-process through an `IDomainEventPublisher` interface in the same transaction; the outbox table and dispatcher come with D-13.' },
  { id: 'D-15', name: 'Hangfire job server',
    re: /Hangfire/i,
    note: 'jobs run as hosted `BackgroundService` classes; Hangfire comes with D-15. Job behavior (schedule, idempotency) is unchanged.' },
];

// Open scope questions (not decided yet): affect the stories/specs listed by the predicate.
export const OPEN = [
  { id: 'D-17', name: 'Single branch (decided 2026-11-11)', decided: true,
    storyIds: ['US-02-09', 'US-02-10', 'US-02-11', 'US-02-12', 'US-02-13', 'US-04-19', 'US-04-20', 'US-04-21', 'US-04-22', 'US-04-27', 'US-04-28'],
    specs: ['02', '04'],
    note: 'the pharmacy has ONE branch: stock transfers between branches, multi-branch stock visibility and rebalancing, branch deactivation, transfer policy and organization-level (cross-branch) reporting are deferred. `branch_id` stays on every branch-scoped table and branch authorization stays in the code (one branch), so several branches can be added back later.' },
  { id: 'D-18', name: 'Patients and prescriptions from day one?',
    epics: ['07', '08'], storyIds: ['US-06-25', 'US-06-26', 'US-06-27'], specs: ['07', '08'],
    note: 'if the pharmacy only sells at first, patients and prescriptions (EPIC-07/08 and the prescription links in US-06-25…27) move out of the first release; Rx-only/controlled enforcement then needs an interim rule.' },
];

export const itemsIn = (text) => ITEMS.filter((i) => i.re.test(text));
