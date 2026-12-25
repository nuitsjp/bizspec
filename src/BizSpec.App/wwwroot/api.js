const $ = selector => document.querySelector(selector);
const $$ = selector => [...document.querySelectorAll(selector)];

// アプリのサーバー（AppHost.cs）が応える要求。path は "/api/" に続く部分で、body があれば POST で送る。
// 応答の JSON を返し、失敗したら理由を Error にする。
const api = async (path, body) => {
  const response = await fetch("/api/" + path, body ? { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) } : {});
  const text = await response.text();
  if (!response.ok) throw new Error(text || response.statusText);
  return text ? JSON.parse(text) : null;
};
