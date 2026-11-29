export interface AccessClaims {
  readonly userId: string;
  readonly email: string;
  readonly isPlatformAdmin: boolean;
  /** Lifetime of the token in milliseconds, independent of the clock of this device. */
  readonly lifetimeMs: number;
}

/** Reads the claims for display and scheduling. The server is the one that verifies them. */
export function decodeClaims(token: string): AccessClaims | null {
  try {
    const base64 = token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
    const bytes = Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));
    const claims = JSON.parse(new TextDecoder().decode(bytes)) as Record<string, unknown>;
    const { sub, email, exp, iat } = claims;
    if (typeof sub !== 'string' || typeof email !== 'string' || typeof exp !== 'number' || typeof iat !== 'number') {
      return null;
    }

    return { userId: sub, email, isPlatformAdmin: claims['platform_admin'] === true, lifetimeMs: (exp - iat) * 1000 };
  } catch {
    return null;
  }
}
