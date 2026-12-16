# Frontend MSO

Frontend em React, TypeScript e Vite. Os passos completos para iniciar a API
com SQLite local e a interface estão no [README principal](../README.md).

Com a API em execução, use o terminal PowerShell:

```powershell
Set-Location frontend
npm ci
npm run dev
```

Abra `http://127.0.0.1:5173`. No modo de desenvolvimento, o Vite encaminha
`/api` para `http://localhost:5000` e `/chat` para `http://localhost:4000`.
