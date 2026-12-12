import type { User } from 'oidc-client-ts'
import { Auth, userManagerSettings, type AuthConfiguration } from './auth'

const configuration: AuthConfiguration = {
  enabled: true,
  role_based_authorization_enabled: true,
  client_id: 'servicepulse',
  authority: 'https://login.example.com/tenant/v2.0',
  audience: 'api://servicecontrol',
  api_scopes: '["api://servicecontrol/access_as_user"]',
  scopes: 'api://servicecontrol/access_as_user openid profile email offline_access',
}

describe('userManagerSettings', () => {
  it('uses the code flow with the published scopes and callbacks on this origin', () => {
    const settings = userManagerSettings(configuration, 'https://hikyaku.example.com')

    expect(settings).toMatchObject({
      authority: 'https://login.example.com/tenant/v2.0',
      client_id: 'servicepulse',
      response_type: 'code',
      scope: 'api://servicecontrol/access_as_user openid profile email offline_access',
      redirect_uri: 'https://hikyaku.example.com/signin-callback',
      silent_redirect_uri: 'https://hikyaku.example.com/silent-renew',
      automaticSilentRenew: true,
    })
  })

  it('keeps tokens in sessionStorage', () => {
    const settings = userManagerSettings(configuration, 'https://hikyaku.example.com')

    expect((settings.userStore as unknown as { _store: Storage })._store).toBe(window.sessionStorage)
  })

  it('explains a missing client ID', () => {
    expect(() => userManagerSettings({ ...configuration, client_id: null }, 'https://hikyaku.example.com')).toThrow(/client ID/)
  })
})

describe('Auth', () => {
  const origin = 'https://hikyaku.example.com'

  it('returns to the page the user signed in from', async () => {
    const auth = new Auth(configuration, origin)
    vi.spyOn(auth.manager, 'signinRedirectCallback').mockResolvedValue({ state: '/deliveries?range=all' } as User)

    expect(await auth.completeSignIn()).toBe('/deliveries?range=all')
  })

  it('returns to the home page when the state is no path on this site', async () => {
    const auth = new Auth(configuration, origin)
    vi.spyOn(auth.manager, 'signinRedirectCallback').mockResolvedValue({ state: 'https://elsewhere.example.com' } as User)

    expect(await auth.completeSignIn()).toBe('/')
  })

  it("says an identity provider the browser can't reach may not allow this origin", async () => {
    const auth = new Auth(configuration, origin)
    vi.spyOn(auth.manager, 'signinRedirectCallback').mockRejectedValue(new TypeError('Failed to fetch'))
    vi.spyOn(auth.manager, 'signinRedirect').mockRejectedValue(new TypeError('Failed to fetch'))

    const message = /couldn't reach the identity provider at https:\/\/login\.example\.com\/tenant\/v2\.0 \(Failed to fetch\)\. Check that the identity provider allows https:\/\/hikyaku\.example\.com as an origin of the client servicepulse/
    await expect(auth.completeSignIn()).rejects.toThrow(message)
    await expect(auth.signIn('/')).rejects.toThrow(message)
  })

  it('passes on other sign-in errors', async () => {
    const auth = new Auth(configuration, origin)
    vi.spyOn(auth.manager, 'signinRedirectCallback').mockRejectedValue(new Error('No matching state found in storage'))

    await expect(auth.completeSignIn()).rejects.toThrow('No matching state found in storage')
  })
})
