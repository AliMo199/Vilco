// Stands in for a model on the user's computer. It answers the connection test and describes every screen as one heading.
import { createServer, type IncomingMessage, type ServerResponse } from "node:http";

interface Text {
  id: string;
  text: string;
  bounds: object;
}

interface ChatRequest {
  messages: [unknown, { content: { type: string; text?: string }[] }];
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
  const text = user.content.find((part) => part.type === "text")?.text ?? "";
  const measurements = /<measurements>\n(.*)\n<\/measurements>/s.exec(text);
  const content = measurements?.[1] === undefined ? { word: "Harbor" } : describeScreen(measurements[1]);
  response.end(
    JSON.stringify({
      choices: [{ message: { role: "assistant", content: JSON.stringify(content) }, finish_reason: "stop" }],
      usage: { prompt_tokens: 100, completion_tokens: 50 },
    }),
  );
}

createServer((request, response) => void answer(request, response)).listen(Number(process.argv[2]), "127.0.0.1");
