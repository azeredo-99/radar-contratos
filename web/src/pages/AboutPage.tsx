import { Link } from "react-router";
import { useTitle } from "../components/States";

export function AboutPage() {
  useTitle("Sobre");
  return (
    <article className="prose">
      <header className="page-head">
        <h1>Sobre este projeto</h1>
        <p className="lede">Uma forma de pesquisar e acompanhar os contratos públicos portugueses, a partir dos dados abertos do Portal BASE.</p>
      </header>

      <h2>De onde vêm os dados</h2>
      <p>
        O IMPIC publica todas as semanas, em dados.gov.pt, um ficheiro por ano com os contratos comunicados ao Portal BASE desde 2012.
        Este projeto lê esses ficheiros todas as segundas-feiras, carrega só os que mudaram e guarda o que mudou em cada contrato.
        A data da última atualização está no fundo de cada página.
      </p>
      <p>Os ficheiros são publicados em domínio público. Este projeto não está ligado ao IMPIC e não corrige os dados: mostra-os como foram publicados e assinala os problemas que encontra.</p>

      <h2>Entidades</h2>
      <p>
        Cada entidade adjudicante e cada empresa é identificada pelo NIF, ou pelo identificador estrangeiro. O mesmo NIF aparece
        muitas vezes com nomes escritos de formas diferentes; a página da entidade junta-as todas e mostra o nome mais usado nos
        últimos dois anos.
      </p>

      <h2>Pessoas singulares</h2>
      <p>
        Um NIF começado por 1, 2, 3 ou 45 pertence a uma pessoa singular. Estas pessoas não têm página própria, não aparecem nas
        pesquisas nem em listas, e o seu NIF não é mostrado. O nome aparece apenas na página do contrato, tal como foi publicado.
        O mesmo vale para os adjudicatários publicados sem NIF, que podem ser pessoas.
      </p>

      <h2>O que os números significam</h2>
      <ul>
        <li>Os valores são os preços contratuais tal como publicados. Os preços zero e negativos não entram nas somas.</li>
        <li>O ano de um contrato é o ano em que foi celebrado.</li>
        <li>Um contrato que desaparece do ficheiro mais recente fica guardado e assinalado, mas sai da pesquisa.</li>
        <li>Os problemas nos dados estão contados na página <Link to="/qualidade">Qualidade dos dados</Link>.</li>
      </ul>

      <h2 id="alertas">Alertas por email</h2>
      <p>
        Qualquer pesquisa com pelo menos uma palavra ou um filtro pode ser seguida por email. Depois de cada atualização semanal,
        quem pediu o alerta recebe um email com os contratos que entraram nos dados desde o email anterior e correspondem à
        pesquisa. Se não houver nenhum, não recebe nada. Um contrato que já existia e foi corrigido não conta como novo.
      </p>
      <p>
        Não há contas nem palavras-passe. O alerta só começa depois de confirmado na ligação que enviamos para o endereço; um
        pedido por confirmar é apagado ao fim de 7 dias. O endereço serve apenas para os alertas e é apagado quando o alerta é
        cancelado, na ligação que vem no fim de cada email ou no botão de cancelar subscrição do programa de email.
      </p>

      <h2 id="sinais">Sinais</h2>
      <p>
        Depois de cada atualização, regras simples assinalam contratos que merecem uma leitura mais atenta. Cada regra tem uma
        página com o que verifica, o limiar e a fonte do limiar, e o que não consegue ver. Um sinal não é prova de irregularidade.
        Não há pontuações de risco nem listas de entidades ordenadas por sinais. <Link to="/sinais">Ver os sinais</Link>.
      </p>

      <h2>Código</h2>
      <p>O código, as decisões de arquitetura e as medições estão no repositório do projeto.</p>
    </article>
  );
}

export function NotFoundPage() {
  useTitle("Página não encontrada");
  return (
    <div className="state">
      <h1>Página não encontrada</h1>
      <p style={{ marginTop: "1rem" }}><Link to="/">Voltar à pesquisa de contratos</Link></p>
    </div>
  );
}
