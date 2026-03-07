#!/bin/bash
set -euo pipefail

# Só executa em sessões remotas do Claude Code na web
if [ "${CLAUDE_CODE_REMOTE:-}" != "true" ]; then
  exit 0
fi

# Instale dependências do projeto aqui quando o tipo for definido
# Exemplos:
#   npm install          (Node.js)
#   pip install -e .     (Python)
#   bundle install       (Ruby)

echo "Session start hook: nenhuma dependência configurada ainda."
