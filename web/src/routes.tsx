import { Navigate, type RouteObject } from 'react-router';
import { Allowed, SignedIn, SignedOut } from './auth/guards';
import { AppLayout } from './layout/AppLayout';
import { RouteError } from './layout/RouteError';
import { lazyPage } from './lib/lazyPage';
import { HomePage } from './pages/home/HomePage';

// Every page is its own file in the build, loaded when it is first opened.
const LoginPage = lazyPage(() => import('./pages/auth/LoginPage'), 'LoginPage');
const ForgotPasswordPage = lazyPage(() => import('./pages/auth/ForgotPasswordPage'), 'ForgotPasswordPage');
const SetPasswordPage = lazyPage(() => import('./pages/auth/SetPasswordPage'), 'SetPasswordPage');
const ChangePasswordPage = lazyPage(() => import('./pages/auth/ChangePasswordPage'), 'ChangePasswordPage');
const UsersPage = lazyPage(() => import('./pages/users/UsersPage'), 'UsersPage');
const NewUserPage = lazyPage(() => import('./pages/users/NewUserPage'), 'NewUserPage');
const UserPage = lazyPage(() => import('./pages/users/UserPage'), 'UserPage');
const RolesPage = lazyPage(() => import('./pages/users/RolesPage'), 'RolesPage');
const AccountPage = lazyPage(() => import('./pages/account/AccountPage'), 'AccountPage');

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
          {
            element: <AppLayout />,
            children: [
              { path: '/', element: <HomePage /> },
              { path: '/settings/account', element: <AccountPage /> },
              {
                element: <Allowed permission="identity.users.read" />,
                children: [
                  { path: '/settings/users', element: <UsersPage /> },
                  { path: '/settings/users/:userId', element: <UserPage /> },
                ],
              },
              { element: <Allowed permission="identity.users.create" />, children: [{ path: '/settings/users/new', element: <NewUserPage /> }] },
              { element: <Allowed permission="identity.roles.read" />, children: [{ path: '/settings/roles', element: <RolesPage /> }] },
            ],
          },
        ],
      },
      { path: '*', element: <Navigate to="/" replace /> },
    ],
  },
];
