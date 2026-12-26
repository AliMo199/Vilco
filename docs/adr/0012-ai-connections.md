# 0012: Everyone brings their own AI

Status: accepted. Replaces the parts of [0006](0006-design-analysis.md) about one provider for the whole server.

Each organization connects the AI service it wants: Anthropic, OpenAI, or any server with OpenAI's chat interface. That
includes Ollama and LM Studio on the same computer. There is no provider in the settings of the server any more.

- Saving a connection is also the permission to send screens to it. The form says so. Changing the address or model starts a
  new revision, and work that was allowed for the old one stops.
- Keys are encrypted for one organization with ASP.NET Core Data Protection. They are never shown, logged or put in the
  audit history. The AI service gets the key with each request and keeps nothing. After restoring a backup without the
  data protection keys, people have to enter their keys again.
- A stored key is only used for the address it was entered for. Otherwise an admin could send a colleague's key to a server
  of their own.
- The connection test shows a picture with one word. Many models answer happily without being able to see.
- Not every server can force a JSON schema. The schema is also in the text, wrapped answers are unpacked, and every answer
  is checked like before.

## Addresses

People choose the address themselves, so Vilco could be made to call systems that only it can reach. The AI service
resolves the name, checks every address, and connects to exactly the address it checked. Link-local addresses, where cloud
servers hand out credentials, are always refused. Public addresses need HTTPS. Private ones are refused unless
`VILCO_AI_ALLOW_PRIVATE` is `true`, which the development scripts set and the production files do not.

So a model on your own computer works when Vilco runs on that computer. A Vilco on the internet cannot reach it, unless
you make the model reachable with HTTPS and a key.
