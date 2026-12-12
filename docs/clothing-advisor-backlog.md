# Clothing Advisor — canonical task dependency matrix

Program #67 and epics #68–81. This matrix tracks completion and scientific eligibility gates for implementation independently of release numbering (no fixed target release). The [program issue](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67) records the current scope split.

| Task | Requires |
|---|---|
| #82 | None |
| #83 | #82 |
| #84 | #82 |
| #85 | None |
| #86 | None |
| #87 | #82, #83, #84, #85, #86 |
| #88 | #87 |
| #89 | #88 |
| #90 | #87, #88 |
| #91 | #89, #90 |
| #92 | #90, #91 |
| #93 | #90, #91 |
| #94 | #87, #90 |
| #95 | #92, #94 |
| #96 | #85, #90, #94 |
| #97 | #96 |
| #98 | #96 |
| #99 | #96 |
| #100 | #96 |
| #101 | #96 |
| #102 | #96 |
| #103 | #93, #96 |
| #104 | #97, #98, #99, #100, #101, #102, #103 |
| #105 | #85, #87, #94, #96 |
| #106 | #89, #91, #105 |
| #107 | #85, #90, #91, #105 |
| #108 | #85, #92, #96, #105 |
| #109 | #85, #96, #105 |
| #110 | #85, #101, #105 |
| #111 | #93, #99, #101, #106, #107, #108, #109, #110 |
| #112 | #87, #105, #106, #107, #108, #109, #110, #111 |
| #113 | #83, #87, #88 |
| #114 | #83, #86, #113 |
| #115 | #82, #87 |
| #116 | #87, #88 |
| #117 | #105, #106, #108, #109, #110, #113 |
| #118 | #83, #87, #113 |
| #119 | #92, #113, #115, #116, #117, #118 |
| #120 | #87, #112, #114, #119 |
| #121 | #84, #87, #120 |
| #122 | #84, #87, #121 |
| #123 | #84, #87, #121, #122 |
| #124 | #84, #92, #121 |
| #125 | #84, #122 |
| #126 | #87, #120 |
| #127 | #121, #122, #123, #124, #125, #126 |
| #128 | #94 |
| #129 | #87, #128 |
| #130 | #115, #128 |
| #131 | #94, #128 |
| #132 | #94, #128 |
| #133 | #94, #112 |
| #134 | #131, #132, #133 |
| #135 | #120, #127 |
| #136 | #120, #127 |
| #137 | #135, #136 |
| #138 | #94, #114, #135 |
| #139 | #137, #138 |
| #140 | #90, #94 |
| #141 | #93, #140 |
| #142 | #92, #140 |
| #143 | #141, #142 |
| #144 | #143 |
| #145 | #93, #103, #126, #141, #143 |
| #146 | #91, #103, #145 |
| #147 | #93, #142, #145 |
| #148 | #139, #146, #147 |
| #149 | #125, #127, #148 |
| #150 | #92, #119, #145, #148 |
| #151 | #139, #149 |
| #152 | #149, #151 |
| #153 | #120, #139, #150, #151, #152 |
| #154 | #90 |
| #155 | #88, #154 |
| #156 | #86, #90, #154 |
| #157 | #97, #98, #99, #155, #156, #161 |
| #158 | #100, #155, #156, #161 |
| #159 | #101, #102, #155, #156, #161 |
| #160 | #96, #156 |
| #161 | #91, #103, #154, #155, #156 |
| #162 | #90, #92, #157, #158, #159, #161 |
| #163 | #154, #155, #161 |
| #164 | #94, #163 |
| #165 | #104, #157, #158, #159, #160, #162, #164 |
| #166 | #116, #125, #128 |
| #167 | #115 |
| #168 | #104, #103 |
| #169 | #163, #168 |
| #170 | #121, #120 |
| #171 | #120, #124 |
| #172 | #151, #152, #153, #144, #165 |
| #173 | #114 |
| #174 | #169, #172, #173 |
| #175 | #134, #172 |
| #176 | #112, #120, #127, #130 |
| #177 | #153, #151, #152, #144 |
| #178 | #139, #153, #165 |
| #179 | #94, #120 |
| #180 | #166, #167, #168, #169, #170, #171, #173 |
| #181 | #87, #120 |
| #182 | #176, #179, #180, #181 |
| #183 | #116, #140 |
| #184 | #140, #104 |
| #185 | #94, #153 |
| #189 | #121, #122, #183, #184 |
| #190 | #127, #189 |
| #191 | #183, #184, #185, #189, #190 |

Release gates: 1.1 #182 plus all 1.1 tasks; 1.2 #177 #178 #174 #165 and all 1.2 tasks; 1.3 #134 #175 and all 1.3 tasks; 1.4 #191 and all 1.4 tasks. Each gate requires previous release acceptance. #186–188 closed duplicates; canonical #183–185. Matrix checked for cycles.

## Research deliverables in the current backlog

- #115 delivers the versioned research activity catalog and deterministic transitions. #128–#130 build and verify the weather components. #117 consumes explicit phase boundary inputs and can complete independently of the weather components.
- #120 checks pinned solver parity, transient convergence and documented chamber comparisons. #121–#127 deliver research comfort and risk assessment with deterministic scenarios. #126 checks physiological inputs independently from comfort and leaves production eligibility disabled.
- Later backlog tasks can build and verify study fixtures, estimators and constraint integration on versioned research scenarios. #145 can exercise eligibility with deterministic fixtures. Real research and unsupported outcomes remain ineligible for recommendations. #176 verifies the integrated research reference cases. Release approval still applies to every feature that ships.

## Post-backlog validation and activation

These are scheduled after current implementation tasks and appear only as downstream work. The original issue numbers in their descriptions record where the gaps were found.

| Follow-up | Requires after the current backlog |
|---|---|
| [#194](https://github.com/Wolodymyr01/WeatherAnalyser/issues/194) Garment data and measured clothing heat transfer | Current backlog |
| [#195](https://github.com/Wolodymyr01/WeatherAnalyser/issues/195) Weather-to-physiology handoff and sourced activity | Current backlog |
| [#196](https://github.com/Wolodymyr01/WeatherAnalyser/issues/196) Independent physiology and comfort calibration | #194 and #195 |
| [#197](https://github.com/Wolodymyr01/WeatherAnalyser/issues/197) Production physiological risk eligibility | #196 |

Any production use of physiological eligibility requires an approved decision under #197 for the intended scenario and population. Release review can accept a scope with research diagnostics and eligibility disabled.
