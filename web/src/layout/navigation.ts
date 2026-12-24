/** One entry of the main menu; shown only when the user holds the permission. Feature pages add their entry here. */
export interface NavigationItem {
  /** `:branchId` is replaced with the active branch. */
  path: string;
  /** Key in the navigation file. */
  label: string;
  permission?: string;
}

export const NAVIGATION: NavigationItem[] = [{ path: '/', label: 'home' }];
