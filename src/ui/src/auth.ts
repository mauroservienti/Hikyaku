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
  readonly #configuration: AuthConfiguration
  readonly #origin: string

  constructor(configuration: AuthConfiguration, origin: string) {
    this.manager = new UserManager(userManagerSettings(configuration, origin))
    this.#configuration = configuration
    this.#origin = origin
  }

  /** Completes the sign-in the identity provider redirected back with, and returns the page the user came from. */
  async completeSignIn(): Promise<string> {
    try {
      const user = await this.manager.signinRedirectCallback()
      return typeof user.state === 'string' && user.state.startsWith('/') ? user.state : '/'
    } catch (error) {
      throw this.#explain(error)
    }
  }

  /** The access token, or undefined when there's no valid one. */
  async token(): Promise<string | undefined> {
    const user = await this.manager.getUser()
    return user && !user.expired ? user.access_token : undefined
  }

  /** Goes to the identity provider, and comes back to <paramref name="returnTo"/>. */
  async signIn(returnTo: string): Promise<void> {
    try {
      await this.manager.signinRedirect({ state: returnTo })
    } catch (error) {
      throw this.#explain(error)
    }
  }

  signOut(): Promise<void> {
    return this.manager.signoutRedirect()
  }

  /**
   * The browser reports a request it can't make, or whose response it may not read, only as a TypeError such as
   * "Failed to fetch". At the identity provider, that's most often a missing allowed origin (CORS).
   */
  #explain(error: unknown): unknown {
    if (!(error instanceof TypeError)) {
      return error
    }

    return new Error(
      `The browser couldn't reach the identity provider at ${this.#configuration.authority} (${error.message}). Check that the identity provider allows ${this.#origin} as an origin of the client ${this.#configuration.client_id}: see "Registering Hikyaku at the identity provider" in docs/deployment.md.`,
    )
  }
}

/** Shown when the API refuses a token the identity provider has just issued. */
export const freshTokenRefused =
  'Hikyaku refused the access token the identity provider has just issued, so signing in again wouldn\'t help. Hikyaku\'s log says why. Often, Hikyaku accepts tokens from a different authority than the one you signed in with: see "Sign-in settings" in docs/deployment.md.'
