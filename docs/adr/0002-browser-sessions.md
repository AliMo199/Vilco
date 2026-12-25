# 0002: Browser sessions

Status: accepted

ASP.NET Core Identity stores accounts. The browser holds an HttpOnly, SameSite=Strict cookie, never a readable token.
The web app and API must share an origin. Requests that change data must also carry the `X-Vilco-Client` header, which
other origins cannot send without a CORS preflight that the API never approves.

- Passwords need 12 characters, with no composition rules. Five failures lock an account for 15 minutes.
- A password reset invalidates other sessions within one minute.
- Users can work before confirming their email, but only confirmed accounts can be added to an organization.
- Registration reveals whether an email address is already used. Rate limiting reduces this, but does not remove it.
