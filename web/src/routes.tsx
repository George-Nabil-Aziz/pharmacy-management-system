import { Navigate, type RouteObject } from 'react-router';
import { SignedIn, SignedOut } from './auth/guards';
import { AppLayout } from './layout/AppLayout';
import { RouteError } from './layout/RouteError';
import { lazyPage } from './lib/lazyPage';
import { HomePage } from './pages/home/HomePage';

// Every page is its own file in the build, loaded when it is first opened.
const LoginPage = lazyPage(() => import('./pages/auth/LoginPage'), 'LoginPage');
const ForgotPasswordPage = lazyPage(() => import('./pages/auth/ForgotPasswordPage'), 'ForgotPasswordPage');
const SetPasswordPage = lazyPage(() => import('./pages/auth/SetPasswordPage'), 'SetPasswordPage');
const ChangePasswordPage = lazyPage(() => import('./pages/auth/ChangePasswordPage'), 'ChangePasswordPage');

export const routes: RouteObject[] = [
  {
    errorElement: <RouteError />,
    children: [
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
    ],
  },
];
