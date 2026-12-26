// Stands in for a model on the user's computer. It answers the connection test, describes every screen as one heading, and
// changes a greeting: wrong at first, and right after the tests complained.
import { createServer, type IncomingMessage, type ServerResponse } from "node:http";

interface Text {
  id: string;
  text: string;
  bounds: object;
}

interface ChatRequest {
  messages: [unknown, { content: string | { type: string; text?: string }[] }];
}

function describeScreen(measurements: string) {
  const { texts } = JSON.parse(measurements) as { texts: Text[] };
  return {
    name: "Named by the model",
    purpose: "Shows that a model on this computer was asked.",
    elements: texts.map((text, index) => ({
      key: `text-${index}`,
      type: index === 0 ? "heading" : "text",
      name: text.text.slice(0, 100),
      text: text.text,
      bounds: text.bounds,
      parentKey: null,
      evidenceIds: [text.id],
      confidence: "high",
    })),
    warnings: [],
  };
}

function changeGreeting(question: string) {
  const isRepair = question.includes("<check_results>");
  return {
    summary: "Greets people with their name.",
    problem: null,
    edits: [
      {
        path: "greet.js",
        action: "replace",
        search: isRepair ? "return `Hi ${name}`;" : 'return "Hello";',
        replace: isRepair ? 'return name ? `Hello ${name}` : "Hello";' : "return `Hi ${name}`;",
      },
      ...(isRepair
        ? []
        : [
            {
              path: "greet-name.test.js",
              action: "create",
              search: "",
              replace:
                'import assert from "node:assert";\nimport test from "node:test";\nimport { greet } from "./greet.js";\n\ntest("uses the name", () => {\n  assert.match(greet("Ada"), /Ada/);\n});\n',
            },
          ]),
    ],
  };
}

async function answer(request: IncomingMessage, response: ServerResponse) {
  response.setHeader("Content-Type", "application/json");
  if (request.method === "GET") {
    response.end(JSON.stringify({ data: [{ id: "small-vision" }] }));
    return;
  }
  const parts: Buffer[] = [];
  for await (const part of request) {
    parts.push(part as Buffer);
  }
  const [, user] = (JSON.parse(Buffer.concat(parts).toString()) as ChatRequest).messages;
  const text =
    typeof user.content === "string" ? user.content : (user.content.find((part) => part.type === "text")?.text ?? "");
  const measurements = /<measurements>\n(.*)\n<\/measurements>/s.exec(text);
  const content = text.startsWith("<files>")
    ? changeGreeting(text)
    : measurements?.[1] === undefined
      ? { word: "Harbor" }
      : describeScreen(measurements[1]);
  response.end(
    JSON.stringify({
      choices: [{ message: { role: "assistant", content: JSON.stringify(content) }, finish_reason: "stop" }],
      usage: { prompt_tokens: 100, completion_tokens: 50 },
    }),
  );
}

createServer((request, response) => void answer(request, response)).listen(Number(process.argv[2]), "127.0.0.1");
