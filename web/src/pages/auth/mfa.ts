import { z } from 'zod';
import { toWesternDigits } from '../../lib/format';

/** The state of two-step sign-in of the signed-in user (GET /auth/mfa). */
export interface MfaStatus {
  /** False when the server is not set up for it. */
  available: boolean;
  enabled: boolean;
  enabledAt: string | null;
  recoveryCodesLeft: number;
  /** The pharmacy requires it for the roles of this user. */
  requiredByPolicy: boolean;
}

export const MFA_STATUS = ['org', 'mfa'];

/** Six digits, also typed in Arabic digits or with a space. */
export const authenticatorCode = z
  .string()
  .transform((v) => toWesternDigits(v).replace(/\s/g, ''))
  .refine((v) => /^\d{6}$/.test(v), 'IDENTITY.MFA_CODE_FORMAT');

/** An authenticator code, or a recovery code such as ABCDE-FGHIJ. */
export const anyCode = z
  .string()
  .transform((v) => toWesternDigits(v).replace(/\s/g, ''))
  .refine((v) => /^(\d{6}|[a-z2-7]{5}-?[a-z2-7]{5})$/i.test(v), 'IDENTITY.MFA_CODE_FORMAT');
