const configuredApiUrl = process.env.MSO_API_URL ?? "http://localhost:5000";
const API = configuredApiUrl.startsWith("http") ? configuredApiUrl : `https://${configuredApiUrl}`;
export const tools = [
    { name: "list_appointments", description: "Lista compromissos entre duas datas (ISO 8601).",
        input_schema: { type: "object", properties: { from: { type: "string" }, to: { type: "string" } } } },
    { name: "find_clients", description: "Busca clientes pelo nome.",
        input_schema: { type: "object", properties: { q: { type: "string" } } } },
    { name: "create_client", description: "Cadastra um cliente.",
        input_schema: { type: "object", properties: { name: { type: "string" }, phone: { type: "string" }, email: { type: "string" }, notes: { type: "string" } }, required: ["name"] } },
    { name: "create_appointment", description: "Agenda um compromisso.",
        input_schema: { type: "object", properties: { title: { type: "string" }, startsAt: { type: "string" }, endsAt: { type: "string" }, clientId: { type: "string" }, notes: { type: "string" } }, required: ["title", "startsAt", "endsAt"] } },
    { name: "confirm_appointment", description: "Confirma um compromisso.",
        input_schema: { type: "object", properties: { id: { type: "string" } }, required: ["id"] } },
    { name: "delete_appointment", description: "Exclui um compromisso. Só execute com confirmed=true depois que o usuário confirmar explicitamente.",
        input_schema: { type: "object", properties: { id: { type: "string" }, confirmed: { type: "boolean" } }, required: ["id"] } },
    { name: "delete_client", description: "Exclui um cliente. Só execute com confirmed=true depois que o usuário confirmar explicitamente.",
        input_schema: { type: "object", properties: { id: { type: "string" }, confirmed: { type: "boolean" } }, required: ["id"] } },
];
async function call(token, method, path, body) {
    const res = await fetch(`${API}${path}`, {
        method,
        headers: { Authorization: `Bearer ${token}`, "Content-Type": "application/json" },
        body: body ? JSON.stringify(body) : undefined,
    });
    const text = await res.text();
    return res.ok ? (text || "ok") : `Erro ${res.status}: ${text}`;
}
// Executa a ferramenta usando o token DO USUÁRIO: a IA nunca tem mais permissão que ele.
export async function runTool(token, name, i) {
    switch (name) {
        case "list_appointments": {
            const p = new URLSearchParams();
            if (i.from)
                p.set("from", i.from);
            if (i.to)
                p.set("to", i.to);
            return call(token, "GET", `/api/appointments?${p}`);
        }
        case "find_clients": return call(token, "GET", `/api/clients?q=${encodeURIComponent(i.q ?? "")}`);
        case "create_client": return call(token, "POST", "/api/clients", { name: i.name, phone: i.phone, email: i.email, notes: i.notes });
        case "create_appointment": return call(token, "POST", "/api/appointments", i);
        case "confirm_appointment": return call(token, "POST", `/api/appointments/${i.id}/confirm`);
        case "delete_appointment":
            if (i.confirmed !== true)
                return "BLOQUEADO: peça confirmação ao usuário antes de excluir.";
            return call(token, "DELETE", `/api/appointments/${i.id}`);
        case "delete_client":
            if (i.confirmed !== true)
                return "BLOQUEADO: peça confirmação ao usuário antes de excluir.";
            return call(token, "DELETE", `/api/clients/${i.id}`);
        default: return "Ferramenta desconhecida.";
    }
}
