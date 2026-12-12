const elements = {
  totalBalance: document.querySelector("#total-balance"),
  accountCount: document.querySelector("#account-count"),
  accountPill: document.querySelector("#account-pill"),
  transactionCount: document.querySelector("#transaction-count"),
  outboxCount: document.querySelector("#outbox-count"),
  projectionLag: document.querySelector("#projection-lag"),
  accountList: document.querySelector("#account-list"),
  transactionList: document.querySelector("#transaction-list"),
  fromAccount: document.querySelector("#from-account"),
  toAccount: document.querySelector("#to-account"),
  apiStatus: document.querySelector("#api-status"),
  toast: document.querySelector("#toast")
};

const money = new Intl.NumberFormat(undefined, { style: "currency", currency: "USD" });
const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" });
let refreshInProgress = false;
let toastTimeout;

async function request(path, options) {
  const response = await fetch(path, {
    ...options,
    headers: { "Content-Type": "application/json", ...options?.headers }
  });
  const body = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(body.message || `Request failed (${response.status})`);
  return body;
}

function showToast(message, isError = false) {
  elements.toast.textContent = message;
  elements.toast.classList.toggle("error", isError);
  elements.toast.classList.add("visible");
  clearTimeout(toastTimeout);
  toastTimeout = setTimeout(() => elements.toast.classList.remove("visible"), 3600);
}

function createText(tag, className, value) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  element.textContent = value;
  return element;
}

function renderAccounts(accounts) {
  elements.accountList.replaceChildren();
  const fromValue = elements.fromAccount.value;
  const toValue = elements.toAccount.value;
  elements.fromAccount.replaceChildren(new Option("Select account", ""));
  elements.toAccount.replaceChildren(new Option("Select account", ""));

  for (const account of accounts) {
    const row = document.createElement("div");
    row.className = "account-row";
    const label = document.createElement("div");
    label.className = "account-id";
    label.append(createText("span", "account-avatar", account.accountId.slice(0, 2).toUpperCase()));
    label.append(createText("span", "", account.accountId));
    row.append(label);
    const projectionIsCurrent = account.balance === account.projectedBalance;
    row.append(createText(
      "span",
      `account-created${projectionIsCurrent ? "" : " projection-pending"}`,
      projectionIsCurrent ? "PROJECTION IN SYNC" : `PROJECTED ${money.format(account.projectedBalance)}`
    ));
    row.append(createText("span", "account-balance", money.format(account.balance)));
    elements.accountList.append(row);
    elements.fromAccount.add(new Option(`${account.accountId} · ${money.format(account.balance)}`, account.accountId));
    elements.toAccount.add(new Option(`${account.accountId} · ${money.format(account.balance)}`, account.accountId));
  }

  if (accounts.some(account => account.accountId === fromValue)) elements.fromAccount.value = fromValue;
  if (accounts.some(account => account.accountId === toValue)) elements.toAccount.value = toValue;
  if (accounts.length === 0) elements.accountList.append(createText("div", "loading-row", "No accounts yet. Create one to get started."));
  elements.accountCount.textContent = accounts.length.toLocaleString();
  elements.accountPill.textContent = accounts.length.toString();
  elements.totalBalance.textContent = money.format(accounts.reduce((sum, account) => sum + account.balance, 0));
}

function renderTransactions(transactions) {
  elements.transactionList.replaceChildren();
  if (transactions.length === 0) {
    const row = document.createElement("tr");
    const cell = createText("td", "loading-row", "No transactions yet. Make your first transfer above.");
    cell.colSpan = 6;
    row.append(cell);
    elements.transactionList.append(row);
    return;
  }

  for (const transaction of transactions) {
    const row = document.createElement("tr");
    row.append(createText("td", "", transaction.transactionId.length > 18
      ? `${transaction.transactionId.slice(0, 8)}…${transaction.transactionId.slice(-6)}`
      : transaction.transactionId));
    row.append(createText("td", "transaction-account", transaction.fromAccount));
    row.append(createText("td", "transaction-account", transaction.toAccount));
    row.append(createText("td", "", money.format(transaction.amount)));
    const status = document.createElement("td");
    status.append(createText("span", "transfer-tag", "COMMITTED"));
    row.append(status);
    row.append(createText("td", "", dateTime.format(new Date(transaction.createdAtUtc))));
    elements.transactionList.append(row);
  }
}

async function refresh() {
  if (refreshInProgress) return;
  refreshInProgress = true;
  try {
    const overview = await request("/api/overview");
    renderAccounts(overview.accounts);
    renderTransactions(overview.transactions);
    elements.transactionCount.textContent = overview.transactions.length.toLocaleString();
    elements.outboxCount.textContent = overview.pipeline.pendingOutbox.toLocaleString();
    elements.projectionLag.textContent = overview.pipeline.projectionLag.toLocaleString();
    elements.apiStatus.textContent = "Online";
    document.querySelector(".stack-title .pulse").style.background = "var(--accent)";
  } catch (error) {
    elements.apiStatus.textContent = "Offline";
    document.querySelector(".stack-title .pulse").style.background = "var(--red)";
    showToast(error.message, true);
  } finally {
    refreshInProgress = false;
  }
}

document.querySelector("#refresh-button").addEventListener("click", refresh);
document.querySelector("#new-transfer-button").addEventListener("click", () => {
  document.querySelector("#transfer-panel").scrollIntoView({ behavior: "smooth", block: "center" });
  elements.fromAccount.focus({ preventScroll: true });
});

document.querySelector("#new-account-button").addEventListener("click", () => {
  document.querySelector("#account-id").value = "";
  document.querySelector("#account-dialog").showModal();
  document.querySelector("#account-id").focus();
});

document.querySelector("#account-form").addEventListener("submit", async event => {
  if (event.submitter?.value === "cancel") return;
  event.preventDefault();
  const button = document.querySelector("#create-account");
  button.disabled = true;
  try {
    const accountId = document.querySelector("#account-id").value.trim();
    await request("/api/accounts", { method: "POST", body: JSON.stringify({ accountId }) });
    document.querySelector("#account-dialog").close();
    showToast(`Account “${accountId}” created.`);
    await refresh();
  } catch (error) {
    showToast(error.message, true);
  } finally {
    button.disabled = false;
  }
});

document.querySelector("#transfer-form").addEventListener("submit", async event => {
  event.preventDefault();
  const button = document.querySelector("#submit-transfer");
  button.disabled = true;
  try {
    const amount = Number(document.querySelector("#amount").value);
    const result = await request("/api/transfers", {
      method: "POST",
      body: JSON.stringify({
        transactionId: crypto.randomUUID(),
        fromAccount: elements.fromAccount.value,
        toAccount: elements.toAccount.value,
        amount
      })
    });
    document.querySelector("#amount").value = "";
    showToast(result.message);
    await refresh();
  } catch (error) {
    showToast(error.message, true);
  } finally {
    button.disabled = false;
  }
});

refresh();
setInterval(refresh, 5000);
