import { ApiError, request } from "./request";

export interface Account {
  id: string;
  email: string;
  displayName: string | null;
}

export async function register(values: { email: string; password: string; displayName: string }): Promise<void> {
  await request("POST", "/api/account/register", values);
}

export async function signIn(values: { email: string; password: string }): Promise<void> {
  await request("POST", "/api/account/login", values);
}

export async function signOut(): Promise<void> {
  await request("POST", "/api/account/logout");
}

/** Returns null when nobody is signed in. */
export async function readAccount(): Promise<Account | null> {
  try {
    return (await request("GET", "/api/account/me")) as Account;
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) {
      return null;
    }
    throw error;
  }
}
