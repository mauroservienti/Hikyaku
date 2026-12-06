import { UserManager, WebStorageStateStore, type UserManagerSettings } from 'oidc-client-ts'

/** <c>GET /api/auth/configuration</c>, in the shape ServiceControl gives ServicePulse. */
export interface AuthConfiguration {
  enabled: boolean
  role_based_authorization_enabled: boolean
  client_id: string | null
  authority: string | null
  audience: string | null
  api_scopes: string | null
  scopes: string | null
}

export const callbackPaths = {
  signIn: '/signin-callback',
  silentRenew: '/silent-renew',
} as const

/**
 * Authorization Code + PKCE with tokens in sessionStorage, as ServicePulse does (docs/design.md section 5.2).
 * Tokens are renewed with a refresh token when the scopes include offline_access, otherwise in a hidden frame.
 */
export function userManagerSettings(configuration: AuthConfiguration, origin: string): UserManagerSettings {
  if (!configuration.authority || !configuration.client_id) {
    throw new Error(
      "Sign-in isn't configured: Hikyaku has no client ID or authority for the UI. Set them in ServicePulse's settings in ServiceControl, or in Hikyaku's Authentication:Spa settings.",
    )
  }

  return {
    authority: configuration.authority,
    client_id: configuration.client_id,
    redirect_uri: origin + callbackPaths.signIn,
    silent_redirect_uri: origin + callbackPaths.silentRenew,
    post_logout_redirect_uri: origin + '/',
    response_type: 'code',
    scope: configuration.scopes ?? 'openid profile email',
    userStore: new WebStorageStateStore({ store: window.sessionStorage }),
    automaticSilentRenew: true,
  }
}

/** Signs the user in, keeps the token fresh and hands it to the API client. */
export class Auth {
  readonly manager: UserManager

  constructor(configuration: AuthConfiguration, origin: string) {
    this.manager = new UserManager(userManagerSettings(configuration, origin))
  }

  /** The access token, or undefined when there's no valid one. */
  async token(): Promise<string | undefined> {
    const user = await this.manager.getUser()
    return user && !user.expired ? user.access_token : undefined
  }

  /** Goes to the identity provider, and comes back to <paramref name="returnTo"/>. */
  signIn(returnTo: string): Promise<void> {
    return this.manager.signinRedirect({ state: returnTo })
  }

  signOut(): Promise<void> {
    return this.manager.signoutRedirect()
  }
}
