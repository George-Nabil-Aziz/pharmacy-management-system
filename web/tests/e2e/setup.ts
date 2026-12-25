import { OWNER, PASSWORD } from './environment.ts';
import { api, signInByApi } from './pharmacy.ts';

/** The Owner replaces the temporary password; the journeys then create their own users. */
export default async function setup() {
  const token = await signInByApi(OWNER.email, OWNER.temporaryPassword);
  await api(token, 'POST', '/auth/password/change', { currentPassword: OWNER.temporaryPassword, newPassword: PASSWORD });
}
