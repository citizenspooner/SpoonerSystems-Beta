let e=0;export function toast(o){const t=document.getElementById("toast");t&&(t.textContent=o,t.classList.add("on"),clearTimeout(e),e=setTimeout(()=>t.classList.remove("on"),2600))}
