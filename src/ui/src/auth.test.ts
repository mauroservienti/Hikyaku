import { userManagerSettings, type AuthConfiguration } from './auth'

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
