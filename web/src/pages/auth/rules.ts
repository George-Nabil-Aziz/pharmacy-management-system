import { z } from 'zod';

export const email = z.string().trim().min(1, 'COMMON.REQUIRED').max(254, 'IDENTITY.EMAIL_INVALID').regex(/^\S+@\S+\.\S+$/, 'IDENTITY.EMAIL_INVALID');

/** Same limits as PasswordPolicy on the server, which also checks common and previously used passwords. */
const newPassword = z
  .string()
  .min(10, 'IDENTITY.PASSWORD_TOO_SHORT')
  .max(128, 'IDENTITY.PASSWORD_TOO_LONG')
  .regex(/\p{L}/u, 'IDENTITY.PASSWORD_MISSING_LETTER')
  .regex(/\d/, 'IDENTITY.PASSWORD_MISSING_DIGIT');

const passwords = { newPassword, confirmPassword: z.string() };
const same = (v: { newPassword: string; confirmPassword: string }) => v.newPassword === v.confirmPassword;
const differ = { path: ['confirmPassword'], message: 'IDENTITY.PASSWORDS_DIFFER' };

export const setPasswordSchema = z.object(passwords).refine(same, differ);
export const changePasswordSchema = z.object({ currentPassword: z.string().min(1, 'COMMON.REQUIRED'), ...passwords }).refine(same, differ);
