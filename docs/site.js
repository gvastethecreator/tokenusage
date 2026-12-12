const viewer = document.querySelector("dialog");
const figures = document.querySelectorAll("figure");
let light = false;

function showView(figure, selected) {
  const link = figure.querySelector(".shot");
  const image = link.querySelector("img");
  for (const button of figure.querySelectorAll("[data-shot]")) {
    button.setAttribute("aria-pressed", button === selected);
  }
  link.href = image.src = `assets/screenshots/${selected.dataset.shot}${light ? "-light" : ""}.webp`;
  image.alt = selected.dataset.alt;
  const theme = figure.querySelector(".theme");
  theme.title = `Switch screenshots to ${light ? "dark" : "light"} mode`;
  theme.setAttribute("aria-label", theme.title);
  theme.querySelector("use").setAttribute("href", light ? "#moon" : "#sun");
}

for (const figure of figures) {
  const shot = figure.querySelector(".shot");
  const image = shot.querySelector("img");
  const caption = figure.querySelector("figcaption span");
  const initial = figure.querySelector('[aria-pressed="true"]');
  initial.dataset.alt = image.alt;
  if (caption) initial.dataset.caption = caption.textContent;

  for (const button of figure.querySelectorAll("[data-shot]")) {
    button.addEventListener("click", () => {
      showView(figure, button);
      if (caption) caption.textContent = button.dataset.caption;
    });
  }

  figure.querySelector(".theme").addEventListener("click", () => {
    light = !light;
    for (const preview of figures) {
      showView(preview, preview.querySelector('[aria-pressed="true"]'));
    }
  });

  function enlarge() {
    viewer.querySelector("a").href = image.src;
    viewer.querySelector("img").src = image.src;
    viewer.querySelector("img").alt = image.alt;
    viewer.showModal();
  }

  shot.addEventListener("click", event => {
    if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    enlarge();
  });
  figure.querySelector(".expand").addEventListener("click", enlarge);
  figure.querySelector(".controls").hidden = false;
}

viewer.addEventListener("click", event => {
  if (event.target === viewer) viewer.close();
});
