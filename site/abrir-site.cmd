@echo off
rem Coloca o site do Alo no ar para os aparelhos da rede. Feche esta janela para tirar do ar.
title Site do Alo
python "%~dp0servidor.py" --rede
pause
