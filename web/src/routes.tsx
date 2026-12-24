import { Navigate, type RouteObject } from 'react-router';
import { SignedIn, SignedOut } from './auth/guards';
import { AppLayout } from './layout/AppLayout';
import { ChangePasswordPage } from './pages/auth/ChangePasswordPage';
import { ForgotPasswordPage } from './pages/auth/ForgotPasswordPage';
import { LoginPage } from './pages/auth/LoginPage';
import { SetPasswordPage } from './pages/auth/SetPasswordPage';
import { HomePage } from './pages/home/HomePage';

export const routes: RouteObject[] = [
  {
    element: <SignedOut />,
    children: [
      { path: '/login', element: <LoginPage /> },
      { path: '/forgot-password', element: <ForgotPasswordPage /> },
      { path: '/reset-password', element: <SetPasswordPage kind="reset" /> },
      { path: '/accept-invitation', element: <SetPasswordPage kind="invitation" /> },
    ],
  },
  {
    element: <SignedIn />,
    children: [
      { path: '/change-password', element: <ChangePasswordPage /> },
      { element: <AppLayout />, children: [{ path: '/', element: <HomePage /> }] },
    ],
  },
  { path: '*', element: <Navigate to="/" replace /> },
];
