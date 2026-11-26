# Portal Libre Expresión

Código fuente de la aplicación web y la API, con pruebas automatizadas.

## Compilar y verificar

La compilación usa Node.js 24 y .NET SDK 10.

Desde la raíz del repositorio, compila el backend con el siguiente comando.

~~~sh
dotnet build backend/PortalLibreExpresion.sln
~~~

Para compilar y probar la interfaz, ejecuta estos comandos.

~~~sh
cd frontend
npm ci
npm run build
npm run test
~~~
