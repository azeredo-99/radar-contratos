import { useEffect, useId, useState, type FormEvent } from "react";
import { Link } from "react-router";
import { ApiError, postJson } from "../api";

type State =
  | { step: "closed" }
  | { step: "open"; error?: string }
  | { step: "sending" }
  | { step: "sent"; email: string };

/**
 * Asks for an email with the new contracts of this search after each weekly update. Nothing is
 * sent until the address confirms, so nobody can sign someone else up.
 */
export function AlertForm({ query }: { query: string }) {
  const [state, setState] = useState<State>({ step: "closed" });
  const [email, setEmail] = useState("");
  const id = useId();

  // A different search starts again.
  useEffect(() => setState({ step: "closed" }), [query]);

  if (state.step === "closed") {
    return (
      <p className="alert-offer">
        <button type="button" className="link-button" onClick={() => setState({ step: "open" })}>
          Receber por email os contratos novos desta pesquisa
        </button>
      </p>
    );
  }

  if (state.step === "sent") {
    return (
      <div className="alert-box" role="status">
        <p><strong>Falta confirmar.</strong> Se o endereço {state.email} estiver certo, recebe dentro de momentos um email
          com uma ligação para confirmar o alerta. Sem confirmação, não enviamos nada.</p>
      </div>
    );
  }

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setState({ step: "sending" });
    try {
      await postJson("/api/alerts", { email: email.trim(), query });
      setState({ step: "sent", email: email.trim() });
    } catch (error) {
      setState({ step: "open", error: message(error) });
    }
  };

  const error = state.step === "open" ? state.error : undefined;
  return (
    <form className="alert-box" onSubmit={submit} noValidate>
      <label htmlFor={id}>Email para os alertas</label>
      <div className="alert-row">
        <input id={id} type="email" autoComplete="email" required value={email}
          onChange={(e) => setEmail(e.target.value)} aria-invalid={error ? true : undefined}
          aria-describedby={error ? `${id}-error` : `${id}-help`} />
        <button type="submit" className="button" disabled={state.step === "sending"}>
          {state.step === "sending" ? "A enviar…" : "Criar alerta"}
        </button>
        <button type="button" className="button button-quiet" onClick={() => setState({ step: "closed" })}>Cancelar</button>
      </div>
      {error && <p id={`${id}-error`} className="state-error small" role="alert">{error}</p>}
      <p id={`${id}-help`} className="small secondary">
        Um email por semana, só quando houver contratos novos. O endereço serve apenas para isto e é apagado quando
        cancelar o alerta. <Link to="/sobre#alertas">Como funciona</Link>
      </p>
    </form>
  );
}

function message(error: unknown): string {
  if (!(error instanceof ApiError)) return "Não foi possível criar o alerta.";
  if (error.errors.email) return "Escreva um endereço de email válido, por exemplo nome@exemplo.pt.";
  if (error.errors.limit) return "Este endereço já tem o número máximo de alertas. Cancele um para criar outro.";
  if (error.errors.query) return "Escolha pelo menos uma palavra ou um filtro antes de criar um alerta.";
  if (error.status === 400) return "Um dos filtros desta pesquisa não é válido.";
  if (error.status === 429) return "Já pediu vários alertas na última hora. Tente mais tarde.";
  if (error.status === 503) return "Não foi possível enviar o email de confirmação. Tente mais tarde.";
  return error.message;
}
