# Manually Inspected Real-World PPE Verification Images

All images in this directory are openly licensed real-world photographs sourced from Wikimedia Commons and resized to max 800px width to keep the repository lightweight.

## 1. `worker_hardhat_site.jpg`
- **Wikimedia Commons Page**: https://commons.wikimedia.org/wiki/File:CDA_Manes_visita_avances_Casa_Barrientos_(51581685541).jpg
- **Author**: U.S. Embassy San Salvador
- **License**: Public Domain (Work of U.S. Federal Government)
- **Manual Visual Inspection**:
  - Indoor building restoration / construction site with multiple people wearing hardhats (white, yellow, orange, blue).
  - Foreground-left person wears both a **white hardhat** AND a **neon yellow-green high-visibility safety vest** (fully compliant for both helmet and vest).
  - Center-right people wear hardhats (orange, blue, yellow) without high-visibility safety vests.

## 2. `worker_concrete_site.jpg`
- **Wikimedia Commons Page**: https://commons.wikimedia.org/wiki/File:01_Hormig%C3%B3n_para_muestras.jpg
- **Author**: Tano4595
- **License**: CC BY-SA 2.5
- **Manual Visual Inspection**:
  - Outdoor construction concrete pour scene.
  - Background-left workers wear hardhats (white and yellow) without safety vests.
  - Center-right worker guiding the concrete chute and far-right observer have their **heads clipped by the top frame border** — a critical real-world visibility edge case where `PersonPpeEvaluator` MUST return `UNCERTAIN` (`head_not_visible_or_clipped`) rather than a false `NoHelmet` violation.

## 3. `worker_no_helmet_site.jpg`
- **Wikimedia Commons Page**: https://commons.wikimedia.org/wiki/File:07314_Gwo%C5%BAdziec_Projekt,_sanok.jpg
- **Author**: Silar
- **License**: CC BY-SA 3.0
- **Manual Visual Inspection**:
  - Single outdoor timber construction worker standing in the center of the frame, full body visible well inside frame borders.
  - Clearly **NOT wearing a hardhat** and **NOT wearing a high-visibility safety vest**.
